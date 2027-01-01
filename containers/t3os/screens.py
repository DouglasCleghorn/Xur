"""Read-only adapter run inside t3os with its existing Python, X11 and Pillow.
One request per line on stdin. No listener, guest install or screenshot files.
"""
import ctypes as c
import io
import json
import os
import signal
import socket
import stat
import struct
import sys

from PIL import Image, ImageGrab

DIRECTORY = "/tmp/t3os-spaces"


def screens():
    # Use the same read-only list operation as t3os-space. Never enumerate
    # /tmp/.X11-unix: headless tests and unrelated users also have displays.
    owner = os.lstat(DIRECTORY)
    if not stat.S_ISDIR(owner.st_mode) or owner.st_uid != os.getuid():
        raise RuntimeError("screen directory unavailable")
    with socket.socket(socket.AF_UNIX) as client:
        client.settimeout(1)
        client.connect(DIRECTORY + "/ctl.sock")
        if struct.unpack("3i", client.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))[1] != os.getuid():
            raise RuntimeError("screen manager unavailable")
        client.sendall(b'{"op":"list"}\n')
        with client.makefile("rb") as stream:
            spaces = json.loads(stream.readline(65536))["spaces"]
    yield 99, "Main desktop"
    for number in range(1, 41):
        label = spaces.get(str(number))
        if isinstance(label, str):
            yield 100 + number, " ".join(label.split())[:80] or f"Agent {number}"


# X11 root captures omit the pointer. XFixes supplies the actual cursor
# shape and hotspot without sending input or moving focus.
class Cursor(c.Structure):
    _fields_ = [("x", c.c_short), ("y", c.c_short),
                ("width", c.c_ushort), ("height", c.c_ushort),
                ("hot_x", c.c_ushort), ("hot_y", c.c_ushort),
                ("serial", c.c_ulong), ("pixels", c.POINTER(c.c_ulong))]


def cursor_reader():
    try:
        x11 = c.CDLL("libX11.so.6")
        fixes = c.CDLL("libXfixes.so.3")
    except OSError:
        return None
    x11.XOpenDisplay.argtypes = [c.c_char_p]
    x11.XOpenDisplay.restype = c.c_void_p
    x11.XCloseDisplay.argtypes = x11.XFree.argtypes = [c.c_void_p]
    fixes.XFixesGetCursorImage.argtypes = [c.c_void_p]
    fixes.XFixesGetCursorImage.restype = c.POINTER(Cursor)

    def draw(image, display):
        connection = x11.XOpenDisplay(display.encode())
        if not connection:
            return
        try:
            result = fixes.XFixesGetCursorImage(connection)
            if not result:
                return
            try:
                cursor = result.contents
                w, h = cursor.width, cursor.height
                if 0 < w <= 256 and 0 < h <= 256 and cursor.pixels:
                    # XFixes returns one premultiplied ARGB pixel per unsigned long.
                    pixels = (c.c_uint32 * (w * h))(*cursor.pixels[:w * h])
                    icon = Image.frombytes("RGBA", (w, h), bytes(pixels), "raw", "BGRa")
                    image.paste(icon, (cursor.x - cursor.hot_x, cursor.y - cursor.hot_y), icon)
            finally:
                x11.XFree(result)
        finally:
            x11.XCloseDisplay(connection)

    return draw


draw_cursor = cursor_reader()


def capture(number, focused):
    display = f":{number}"
    try:
        image = ImageGrab.grab(xdisplay=display)
        if draw_cursor:
            draw_cursor(image, display)
        image.thumbnail((1440, 900) if focused else (800, 500), Image.Resampling.BILINEAR)
        data = io.BytesIO()
        image.save(data, "JPEG", quality=82 if focused else 76, subsampling=0)
        return data.getvalue()
    except (OSError, ValueError):
        # A display can disappear between listing and capture.
        return b""


def respond(visible, focus):
    metadata, frames = [], []
    for number, name in screens():
        jpeg = capture(number, number == focus) if number in visible else b""
        metadata.append({"display": number, "name": name, "size": len(jpeg)})
        if jpeg:
            frames.append(jpeg)
    header = json.dumps(metadata, separators=(",", ":")).encode()
    sys.stdout.buffer.write(struct.pack(">I", len(header)) + header)
    for frame in frames:
        sys.stdout.buffer.write(frame)
    sys.stdout.buffer.flush()


def serve():
    while True:
        # End on idle, including when podman loses its parent or a display hangs.
        signal.alarm(6)
        request = sys.stdin.buffer.readline(1024)
        if not request:
            return
        respond(*json.loads(request))


if __name__ == "__main__":
    serve()
