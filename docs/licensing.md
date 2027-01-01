# Licensing

Xur's original application code, tools, documentation and website are open source
under the [MIT License](../LICENSE). Keep that copyright and license notice with
copies or substantial portions of Xur. Contributions to Xur use the same license
unless a file explicitly states otherwise.

Third-party material retains its existing copyright and license. Xur's MIT
license does not replace licenses for Bazzite/Fedora packages, NVIDIA components,
Sunshine, the native console and its libraries, KDE protocols, fonts, NuGet
packages, container images, games or downloaded model weights.

Existing notices include:

- The agent uses Tmds.DBus.Protocol under its MIT license. The upstream
  copyright and license notices ship in `agent/licenses/Tmds.DBus-COPYING`.

- Microsoft's MsQuic transport is MIT licensed. The manager includes the
  matching upstream `LICENSE`, `THIRD-PARTY-NOTICES` and distribution metadata
  under `control/licenses/msquic/`.

- Guided-calibration reference photograph: Hugging Face documentation-images,
  **CC BY-NC-SA 4.0**, unchanged. Attribution, pinned source and the full license
  ship in `containers/robot/wwwroot/reference/NOTICE.txt` and
  `CC-BY-NC-SA-4.0.txt`. The photograph is not MIT licensed.

- Sunshine: `tools/Xur.Streaming/LICENSE`, its pinned upstream information, and
  license files retained in the extracted streaming runtime.
- The Moonlight client workload downloads [Moonlight Qt](https://packages.fedoraproject.org/pkgs/moonlight-qt/moonlight-qt/index.html)
  and missing libraries from Fedora into a dedicated account's home. The
  extracted runtime retains the packages' own licenses under `usr/share/licenses`.
- The Steam Link client workload installs [Valve's proprietary Steam Link app](https://flathub.org/en/apps/com.valvesoftware.SteamLink)
  from Flathub on first use. The app and runtime are distributed separately
  from Xur and retain their own licenses and third-party notices.
- Virtual-display protocol: `tools/Xur.VirtualDisplay/COPYING` and the copyright
  notices in `screencast.xml`.
- Console runtime: upstream information in `tools/Xur.Console/upstream-lock.json`
  and license files collected by its build script.
- Profile switcher: original helper code is MIT; Qt, KDE KGlobalAccel, libevdev,
  libudev and their runtime dependencies retain their upstream licenses. Its
  runtime includes collected RPM license notices and `dependencies.json` with
  exact package versions, license declarations and corresponding source RPMs.
- IBM Plex Sans: `src/Xur.Control/wwwroot/fonts/OFL.txt`, also copied to the public
  website alongside the font.
- The Unsloth Studio launcher uses the [Unsloth mark from Lobe Icons](https://github.com/lobehub/lobe-icons/blob/master/packages/static-svg/icons/unsloth-color.svg).
  LobeHub's MIT notice ships in `src/Xur.Control/wwwroot/icons/unsloth-LICENSE.txt`.
  The Unsloth name and logo remain trademarks of the Unsloth team.
- GitHub mark in the website header: GitHub Octicons, MIT; notice shipped in
  `website/assets/github-mark-LICENSE.txt`.
- .NET in T3: Microsoft's verified SDK archives retain `LICENSE.txt` and
  `ThirdPartyNotices.txt` in the persistent SDK installation. The C# MCP retains
  Xur's `LICENSE` and this document, plus the original NuGet distributions under
  each selected build's `app/licenses/`, including dependency notices and metadata.
  The official ModelContextProtocol SDK and hosting dependencies retain their
  upstream licenses; they are not relicensed as Xur code.
- GitHub CLI in T3's persistent home: upstream MIT license from the verified
  official release archive, retained at `~/.local/share/gh/LICENSE`.
- USB updater: TeeForge and System.CommandLine retain their MIT licenses.
  LibArchive.Net uses [BSD-2-Clause](https://github.com/jas88/libarchive.net/blob/31e5dd26941e1d65a35818562c23ee42064498d0/LICENSE.md);
  its bundled native libarchive and dependencies retain their upstream notices.
  These NuGet packages are restored during file-based app builds and are not
  relabeled under Xur's license.
- OS packages and container images: their upstream license/source notices.
- [QEngine](https://github.com/bpx03/QEngine/blob/main/LICENSE) is MIT licensed.
  Xur downloads its container separately. The image dependencies and selected
  model checkpoints retain their own licenses.
- Robotics tools: LeRobot and XLeRobot retain Apache-2.0 notices; pygame retains
  LGPL-2.1-or-later; PyTorch, torchvision and TorchCodec retain their respective
  BSD notices. The pinned XLeRobot source/license remains in the prepared image,
  Python package distributions retain their notices, and `/opt/licenses/` carries
  Xur's license and this document. Other Python/OS dependencies retain their own
  licenses, including the minimal discovery image's Feetech SDK, pyserial,
  DeepDiff, NumPy, tqdm and draccus package notices. No model weights are bundled
  or relabeled as MIT.
- Offline robotics simulation: upstream XLeRobot models retain their Apache-2.0
  notice, copied into each recording run as `XLeRobot-LICENSE`. MuJoCo retains
  Apache-2.0, NumPy its BSD notice, and Pillow its HPND notice. These dependencies
  stay in the local simulation environment and are not relabeled as MIT.
- Offline emote video export: imageio-ffmpeg 0.6.0 retains its
  [BSD-2-Clause license](https://github.com/imageio/imageio-ffmpeg/blob/v0.6.0/LICENSE)
  (copyright 2019–2025, imageio). Its installed distribution retains that notice.
  The Linux x86-64 wheel used for these previews supplies FFmpeg 7.0.2-static;
  its `-version` output enables GPL, version 3 and libx264, and its `-L` output
  declares GPL-3.0-or-later. Do not describe this executable as LGPL-only:
  [FFmpeg's license guidance](https://ffmpeg.org/legal.html) explains how optional
  GPL components affect the build. The encoder and Python wrapper stay in the
  ignored offline authoring environment; neither is included in the robot app
  or `.xuremot` files. Export receipts record the encoder version and binary
  SHA-256. Candidate bundles carry the generated MP4, recording data, Xur's
  `LICENSE` and this `licensing.md`, plus `XLeRobot-LICENSE` for the upstream
  model provenance. The generator's original gesture definitions remain MIT;
  the model and third-party tools retain their own licenses.
- Robotics marker artwork: the generator downloads unmodified
  `tagStandard41h12` patterns from AprilRobotics/apriltag-imgs at
  `f3fd9a7add5bfd82a886fc65240fdb8e3c9ac5a1`. That artwork retains its
  BSD-2-Clause notice in the generated `AprilTag-LICENSE.txt` and on the PDF
  instructions page. Xur's original printing generator remains MIT licensed.
- Robotics marker detector: the C adapter uses AprilTag at
  `b7c0ebe9aa20f82ec7a828579004f9e706bfecd9`, retaining its BSD-2-Clause notice
  in the ignored upstream checkout. Keep that notice with any distributed
  detector. The prepared robotics tools image includes the pinned source and
  `/opt/licenses/AprilTag-LICENSE.md`. The original C, Python and .NET survey
  wrappers are MIT licensed.
- Model weights: each selected repository's own license; the model catalog keeps
  the model repository, license and revision. MIT licensing of Xur does not grant
  rights to third-party models or games.

App bundles carry Xur's `LICENSE` and this notice in `licensing.md`. Installer
images also carry them under `/usr/share/licenses/xur/`. Existing bundled
third-party notices remain in their component directories.

- The [Moonlight Web](https://github.com/MrCreativ3001/moonlight-web-stream)
  viewer and separately installed web server retain their upstream
  GPL-3.0-or-later license. Control includes the viewer's `LICENSE.txt` and
  `SOURCE.txt` under `wwwroot/vendor/moonlight-web/`. The latter identifies
  the exact source tag and archive digest. Retain the corresponding source
  for each distributed build and make it available alongside the binaries.
- Files grid: AG Grid Community (MIT), selected in `src/Xur.Control/libman.json`.
  LibMan restores its JavaScript and copyright notice during the build; both
  ship under `wwwroot/vendor/ag-grid/`. No Enterprise modules are used.
- Robot setup live updates: Microsoft's SignalR JavaScript client (MIT), selected
  in `containers/robot/libman.json`. LibMan restores its browser bundle, the
  matching ASP.NET Core MIT license and package third-party notices into ignored
  build paths; all three ship under `wwwroot/vendor/signalr/`.
- The optional [t3os](https://github.com/pingdotgg/t3os) environment downloads
  the upstream release at installation. Inside the guest,
  `/usr/local/share/t3os/guide/LICENSE` retains its MIT notice (copyright
  2026 T3 Tools Inc.). The desktop fonts retain their OFL notices in
  `/usr/local/share/fonts/t3os/`. Ubuntu packages, Chrome and the agents and
  development tools installed in the guest retain their own terms and notices.
- T3 Code workload: T3 Code is MIT licensed, copyright T3 Tools Inc.
  The prepared image retains the upstream license at `/opt/t3/LICENSE`. The
  native installer keeps the complete distribution, including dependency notices,
  in the persistent home volume. The Node/Debian base and
  installed OS packages retain their own licenses. Xur's MIT license applies to
  the integration code, not a relicensing of those components.
  Optional Codex, Claude Code and OpenCode installation downloads the pinned npm
  packages into the user's T3 volume and retains their package notices. These
  tools and their subscription services remain subject to their respective
  upstream licenses and terms; they are not included under Xur's MIT license.

`xurutil` uses Microsoft's MIT-licensed `System.CommandLine` and the .NET Native
AOT runtime, plus [TeeForge](https://github.com/DouglasCleghorn/TeeForge) 0.1.0
(MIT, copyright Doug Cleghorn). The shared `Xur.IO` library also brings TeeForge
into the application services. Published `licenses/` directories carry the
TeeForge license and third-party notices (including its .NET/System.IO.Hashing
notices). The utility additionally carries the command-line library license,
.NET license and runtime third-party notices. These ship in the
application bundle under `host/licenses/` and in the installer under
`/usr/share/licenses/xurutil/`; independent recovery and shared station helper
copies retain their notices too.

## Robot dashboard container

The original `containers/robot` application is covered by Xur's MIT license.
Its Native AOT executable includes .NET/ASP.NET Core code; the image retains
Microsoft's `LICENSE.txt` and `ThirdPartyNotices.txt` under `/app/licenses/`,
alongside Xur's license and this document. The `mcr.microsoft.com` SDK and
runtime-dependencies images retain their upstream and operating-system licenses.
The image retains the managed CPython distribution and its license under
`/opt/python/`. The build uses uv to select the current Python 3.12 patch
release for pygame compatibility. The dashboard ships SignalR locally as
described above.

The `containers/robot-cluster` Native AOT receiver ships Xur's MIT license and
this document, plus the .NET license and third-party notices. Recording manifests
and byte-for-byte backups preserve user data; they do not change dataset or
model-weight licenses.

- VictoriaMetrics single-node: Apache-2.0, pinned by `eng/toolchain-lock.json`.
  `eng/prepare-metrics.py` verifies the official binary archive and its upstream
  license; the app bundle retains `agent/victoriametrics/LICENSE`, vendored
  dependency notices under `licenses/`, and `upstream.json`. Xur's MIT license does not relicense VictoriaMetrics.

T3's additional agent tools retain their upstream licenses. uv/uvx use the
[MIT or Apache-2.0 licenses](https://github.com/astral-sh/uv); micromamba uses
[BSD-3-Clause](https://github.com/mamba-org/mamba/blob/main/LICENSE).
Their notices are saved under `~/.local/share/uv/LICENSE-*` and
`~/.local/share/mamba/LICENSE`.
The conda-forge utility environment retains package metadata and upstream notices
in the persistent `~/.local/share/mamba/pkgs` cache (each package's `info/licenses`
and `info/about.json`). These include ripgrep, fd, jq, Git LFS, rsync, zip/unzip,
SQLite and their dependencies; they are not relicensed as Xur code.

## audio.cpp

The optional audio.cpp workloads download upstream GHCR images at runtime.
[audio.cpp](https://github.com/0xShug0/audio.cpp) is copyright 2026 ShugoAI LLC,
licensed under [Apache-2.0](https://github.com/0xShug0/audio.cpp/blob/main/LICENSE).
Upstream dependencies and downloaded audio model packages retain their separate
notices and license terms; Xur does not relicense them as MIT.

### Optional SMB runtime

Network shares install Samba and its dependencies from Fedora's current package
repositories into a locally built image based on `quay.io/fedora/fedora:latest`.
Samba is GPL-licensed, not MIT; Fedora package metadata and upstream copyright
and license files remain in the image (including `/usr/share/licenses`). Xur
neither relabels these packages nor embeds their binaries in its application
bundle. See [Samba licensing](https://www.samba.org/samba/docs/GPL.html).

T3's Docker Engine, containerd, runc, RootlessKit, Compose and Buildx retain their
upstream licenses and dependency notices. The signed upstream Debian packages
are extracted into `~/.local/share/xur-docker/versions/`; their original
`usr/share/doc/*/copyright` files remain with each installation. These components
are not relicensed as Xur code. DinD's OS prerequisites retain the base image's
package copyright notices.

T3's optional native host runtime uses conda-forge packages for Node.js, Python,
Git, OpenSSH, curl, ripgrep and Bash. Those components retain their respective
licenses; their metadata, upstream notices and source information remain in
`~/.local/share/mamba/pkgs/*/info/`. The systemd service binds host binaries and
libraries without relicensing or copying the host OS into a new distribution.
