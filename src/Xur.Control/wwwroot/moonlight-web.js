(() => {
    const launch = document.getElementById('launch');
    const status = launch.querySelector('[role=status]');
    const start = launch.querySelector('button');
    start.onclick = connect;
    if (start.hidden) connect();

    async function connect() {
        start.hidden = true;
        status.textContent = 'Connecting to the desktop… The first connection downloads Moonlight Web.';
        try {
            const path = location.pathname.replace(/\/$/, '');
            const response = await fetch(path + '/prepare', {
                method: 'POST',
                headers: { RequestVerificationToken: document.querySelector('meta[name=request-token]').content },
                redirect: 'error',
            });
            const session = await response.json();
            if (!response.ok) {
                status.textContent = session.error || 'Start workstation streaming and try again.';
                start.hidden = false;
                return;
            }
            // Rebuild the upstream query from the server-selected host and app.
            // A pasted URL may choose a bitrate but never a host or a transport.
            const requested = new URLSearchParams(location.search).get('bitrate');
            const bitrate = ['5000', '10000', '20000', '40000'].includes(requested) ? requested : '10000';
            const query = new URLSearchParams({
                hostId: session.hostId,
                appId: session.appId,
                dataTransport: 'websocket',
                bitrate,
                videoSize: '720p',
            });
            history.replaceState(null, '', path + '?' + query);
            window.__CONFIG_JS__ = { path_prefix: path + '/' + session.ticket };
            document.title = session.name + ' · Moonlight Web';
            controls(session.name);
            const client = document.createElement('script');
            client.src = '/vendor/moonlight-web/stream.js';
            client.onerror = () => {
                launch.hidden = false;
                status.textContent = 'Unable to load the local Moonlight Web viewer. Refresh this tab to retry.';
            };
            launch.hidden = true;
            document.getElementById('sidebar-root').hidden = false;
            document.body.append(client);
        } catch {
            status.textContent = 'Connection failed. Check that you are signed in and streaming is ready.';
            start.hidden = false;
        }
    }

    function controls(screenName) {
        const root = document.querySelector('#sidebar-root'),
            menu = document.querySelector('#sidebar-parent'),
            tab = document.querySelector('#sidebar-button');
        const shortcut = 'Ctrl+Alt+M';
        tab.setAttribute('aria-controls', menu.id);
        tab.setAttribute('aria-keyshortcuts', 'Control+Alt+M');
        menu.setAttribute('role', 'region');
        menu.setAttribute('aria-label', 'Desktop controls');
        function sync() {
            const open = root.classList.contains('sidebar-show');
            tab.setAttribute('aria-expanded', String(open));
            menu.inert = !open;
            tab.setAttribute('aria-label', open ? 'Close desktop controls' : 'Open desktop controls');
            tab.title = tab.getAttribute('aria-label') + ' (' + shortcut + ')';
        }
        new MutationObserver(sync).observe(root, { attributes: true, attributeFilter: ['class'] });
        sync();
        window.addEventListener(
            'keydown',
            (event) => {
                if (
                    (event.ctrlKey && event.altKey && event.code === 'KeyM') ||
                    (event.key === 'Escape' && !event.repeat && root.classList.contains('sidebar-show'))
                ) {
                    event.preventDefault();
                    event.stopImmediatePropagation();
                    if (!event.repeat) {
                        window.app?.getStream()?.getInput()?.raiseAllKeys?.();
                        document.exitPointerLock?.();
                        tab.click();
                        tab.focus({ preventScroll: true });
                    }
                }
            },
            true,
        );
        const menuWatch = new MutationObserver(() => {
            const block = menu.querySelector('.sidebar-stream'),
                grid = menu.querySelector('.sidebar-stream-buttons');
            if (!block || grid?.children.length !== 6) return;
            menuWatch.disconnect();
            // Keep the native handlers. If the upstream menu changes, leave it intact
            // instead of binding familiar labels to the wrong actions.
            const native = new Map(Array.from(grid.children, (b) => [b.textContent.trim(), b]));
            const actions = ['Send Keycode', 'Lock Mouse', 'Keyboard', 'Fullscreen', 'Stats', 'Exit'].map((text) =>
                native.get(text),
            );
            if (actions.some((button) => !button)) return;
            const [key, lock, kbd, full, stats, exit] = actions;
            const header = document.createElement('header');
            header.innerHTML = '<h1></h1><span>Moonlight Web</span>';
            header.querySelector('h1').textContent = screenName;
            block.prepend(header);
            const updateSize = () => {
                const v = document.querySelector('.video-stream');
                const width = v?.videoWidth || v?.width,
                    height = v?.videoHeight || v?.height;
                if (width && height)
                    header.querySelector('span').textContent = 'Moonlight Web · ' + width + ' × ' + height;
            };
            document.addEventListener('resize', updateSize, true);
            document.addEventListener('loadedmetadata', updateSize, true);
            const monitor = new ResizeObserver(updateSize);
            monitor.observe(document.getElementById('root'));
            const decorate = (button, name, path) => {
                button.innerHTML =
                    '<svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><path d="' +
                    path +
                    '"/></svg>' +
                    name;
            };
            const fullPath = 'M4 9V4h5m6 0h5v5m0 6v5h-5m-6 0H4v-5';
            decorate(full, 'Fullscreen', fullPath);
            document.addEventListener('fullscreenchange', () =>
                decorate(full, document.fullscreenElement ? 'Windowed' : 'Fullscreen', fullPath),
            );
            decorate(
                kbd,
                'Keyboard',
                'M4 5h16q2 0 2 2v10q0 2-2 2H4q-2 0-2-2V7q0-2 2-2ZM6 9h.1M10 9h.1M14 9h.1M18 9h.1M6 12h.1M10 12h.1M14 12h.1M18 12h.1M9 15h6',
            );
            decorate(key, 'Send key', 'M5 5h14v14H5ZM9 12l3-3 3 3m-3-3v6');
            decorate(lock, 'Lock mouse', 'M5 11V9a7 7 0 0 1 14 0v6a7 7 0 0 1-14 0ZM12 6v3');
            decorate(stats, 'Statistics', 'M4 19h16M6 15v-4m6 4V4m6 11V8');
            decorate(exit, 'Disconnect', 'M10 4H5v16h5m-1-8h12m-4-4 4 4-4 4');
            exit.className = 'disconnect';
            exit.title = 'Disconnect and leave the workstation running';
            const audio = document.createElement('button');
            let muted = false;
            const showSound = () =>
                decorate(
                    audio,
                    muted ? 'Unmute' : 'Mute',
                    'M3 9h4l5-4v14l-5-4H3Z' + (muted ? 'M16 10l5 5m0-5-5 5' : 'M16 9q3 3 0 6m3-9q6 6 0 12'),
                );
            showSound();
            audio.onclick = async () => {
                // The transport can render via a media track or a Web Audio sink.
                const el = document.querySelector('audio');
                if (el) {
                    el.volume = muted ? 1 : 0;
                    for (const track of el.srcObject?.getAudioTracks() ?? []) track.enabled = muted;
                    if (muted) el.muted = false;
                } else {
                    let player = window.app?.getStream()?.getAudioPlayer();
                    while (player && !player.audioContext) player = player.getBase?.();
                    const sound = player?.audioContext;
                    if (!sound) return;
                    if (muted) await sound.resume();
                    else await sound.suspend();
                }
                muted = !muted;
                showSound();
            };
            grid.replaceChildren(full, audio, kbd, key, lock, stats);
            for (let [id, text] of [
                ['mouseMode', 'Mouse mode'],
                ['touchMode', 'Touch mode'],
            ])
                block.querySelector('label[for="' + id + '"]').textContent = text;
            const bit = document.createElement('div');
            bit.innerHTML =
                '<label for="kbps">Video bitrate</label><select id="kbps"><option value="5000">5 Mbps</option><option value="10000">10 Mbps</option><option value="20000">20 Mbps</option><option value="40000">40 Mbps</option></select>';
            const rate = bit.querySelector('select'),
                url = new URL(location.href),
                initial = url.searchParams.get('bitrate') || '10000';
            rate.value = initial;
            const apply = document.createElement('button');
            apply.textContent = 'Reconnect to apply bitrate';
            apply.className = 'reconnect';
            apply.hidden = true;
            rate.onchange = () => (apply.hidden = initial === rate.value);
            apply.onclick = async () => {
                apply.disabled = true;
                url.searchParams.set('bitrate', rate.value);
                await window.app.getStream().stop();
                location.replace(url);
            };
            const note = document.createElement('small');
            note.textContent = 'The workstation will keep running.';
            block.append(bit, apply, exit, note);
            tab.focus({ preventScroll: true });
        });
        menuWatch.observe(menu, { childList: true, subtree: true });
    }
})();
