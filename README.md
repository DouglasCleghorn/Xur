![Xur — image-based OS for GPU workload profiles](docs/assets/xur-header.png)

Xur is [MIT-licensed open source](LICENSE).

Xur turns a GPU-equipped PC into a server you manage from a browser. Save profiles
that allocate GPUs to gaming desktops, language models, speech services, and
containers, then switch between those profiles from a single control panel.

Xur uses the upstream Bazzite KDE NVIDIA-open operating system, with a separate,
signed application bundle for its web interface and workload manager.

**Status: preview development.** Single-workstation gaming and Sunshine hosting
have been exercised on RTX 3090 hardware. The Moonlight and Steam Link clients
and direct server pairing still need two-machine hardware tests. Multiple workstations
and USB/hub assignment are implemented. Physical isolation and reboot acceptance
testing are still in progress. See [current documentation and validation status](docs/README.md)
and [multiseat validation](docs/architecture/multiple-workstations.md).

[Getting started](docs/usage/getting-started.md) ·
[Releases](https://github.com/DouglasCleghorn/Xur/releases) ·
[Build from source](docs/development/build.md) ·
[Report an issue](https://github.com/DouglasCleghorn/Xur/issues)

## What you can do

- **Switch workload profiles.** Independent workloads load and unload in parallel.
  A failed workload does not discard successful siblings; resume retries unfinished
  work, and cancel stops queued work.
- **Run local or streamed desktops.** Assign a GPU and user to each workstation.
  Sunshine streams to Moonlight with required encryption. Named workstations keep
  pairing across profile changes, including GPU reassignment.
- **Play on another Xur PC.** Load a [Steam Link client](docs/usage/steam-link-client.md)
  for Steam Remote Play or a [Moonlight client](docs/usage/moonlight-client.md)
  for Sunshine. Both run directly on the TV's GPU without a local workstation
  or desktop login. With Moonlight, [link servers you own](docs/architecture/links.md)
  for desktop discovery and automatic pairing, or connect directly to an
  external streaming server.
- **Reuse a [seat](docs/usage/seats.md).** Group a display GPU, controllers and
  USB devices or hubs. Choose the same seat for a workstation, Steam Link or
  Moonlight in different profiles. Unique serial numbers follow port moves.
  Devices without reliable serials use their physical connection. A primary workstation or streaming
  client receives unassigned input and built-in audio.
- **Serve and test models.** Browse downloaded models, scan attached storage, copy
  active LLM endpoint URLs, test chat, and retain benchmark results with workload
  and sampled VRAM context. Model data persists between reboots.
- **Run T3 Code.** Keep coding projects and sessions in a persistent workload,
  then connect a phone or desktop with a pairing link or QR code from Xur.
  See [T3 Code](docs/usage/t3-code.md).
- **Run t3os.** Give agents a separate Ubuntu system with persistent tools,
  a graphical desktop and its own [t3os updates](docs/usage/t3os.md).
- **Manage the host.** Monitor GPUs, NVLink, storage and network usage; browse files;
  configure time, HF credentials, API keys, and backups; apply app and OS updates.
- **Prepare an XLeRobot.** A Robotics workload provides local calibration,
  Xbox demonstrations, ACT training, reviewed emotes and task APIs. Physical
  robot acceptance remains open; see [Robotics](docs/usage/robotics.md).

## Example profiles

A four-GPU machine can allocate one GPU to each desktop and the remaining pair
to a language model:

![Example: two workstations and a two-GPU language model on a four-RTX-3090 host](docs/assets/workstations-and-llm.png)

This diagram illustrates allocation ideas. Exact model, quantization, engine and
GPU compatibility must be checked for the selected recipe. They are not benchmark
results. GPU allocations are exclusive; NVLink does not make separate cards one
shared memory pool for every application.

## Quick start

1. **Prepare the host.** Use a UEFI machine with an
   [x86-64-v2 CPU or newer](https://learn.microsoft.com/en-us/dotnet/core/compatibility/jit/11/minimum-hardware-requirements)
   and a target disk of at least
   64 GiB. Internet access is required by the online installer. Build the ISO using
   the [build guide](docs/development/build.md), or use installer media when offered
   with a release.
2. **Install from the console.** Boot the ISO and use **Setup and installation**
   to save the server name, configure Ethernet or Wi-Fi, and review the target
   disk. Confirm **Yes** to erase it. **The selected disk is erased.**
   Reboot when the Bazzite download and installation finish. Wi-Fi settings persist.
3. **Create the required account.** After reboot, open the displayed HTTPS address
   on port **8443**, accept the machine's self-signed certificate, and enter the
   console token. Create the administrator account in your browser; Chrome or your
   password manager can suggest and save a strong password. Tailscale is available
   after installation. Direct HTTPS supports HTTP/3 when UDP **8443** is reachable
   and the client trusts the certificate. Keep TCP **8443** open for HTTP/2 and HTTP/1.1.
   For the Tailscale HTTPS address, allow TCP **443** for Serve and UDP **443**
   for HTTP/3 between the client and Xur on the tailnet.
4. **Create a profile.** Open **Profiles**, add a workstation or model workload,
   select its GPUs, and save. Use the expanded profile picker on **Home** to load it.
   The first model start downloads its selected model files and current engine image.
5. **Use it.** Open **Workstations → Connect with Moonlight** for pairing instructions,
   **LLM endpoints** for client URLs, or **Model lab** for test chat and benchmarks.

Follow the [complete guide](docs/usage/getting-started.md) for persistent desktop
users, headless streaming, USB assignment, API authentication, and updates.
Use **Switch profile** or **Ctrl + Alt + P** in the web manager to review and load
another profile. Workstations also provide a native Plasma switcher; see
[profile shortcuts and controller controls](docs/usage/profiles.md).

## Documentation

| Task | Guide |
| --- | --- |
| Install and write USB media | [Installation](docs/usage/install.md), [Rufus](docs/usage/rufus.md), [refresh an installer USB](docs/usage/update-installer-usb.md) |
| Configure Wi-Fi or static IPs | [Network settings and answer YAML](docs/usage/answer-file.md) |
| Workstation identity and Moonlight | [Named workstations](docs/usage/workstation-identities.md), [workstations and models](docs/usage/workstations-and-models.md) |
| Profiles and inference APIs | [Profiles](docs/usage/profiles.md), [API keys](docs/usage/api-keys.md) |
| Model selection | [Model catalog](docs/usage/model-catalog.md) |
| Robot setup, demonstrations and task APIs | [Robotics](docs/usage/robotics.md) |
| Files, storage and GPUs | [File management](docs/usage/files.md), [Storage](docs/usage/storage.md), [GPU monitoring](docs/usage/gpu-monitoring.md) |
| Updates and local builds | [OS updates](docs/usage/updates.md), [application updates](docs/usage/application-updates.md) |
| Security boundaries | [Request security](docs/architecture/request-security.md), [multiple workstations](docs/architecture/multiple-workstations.md) |

## Development

See the [build prerequisites](docs/development/build.md) before building media.
For an existing development environment:

```bash
bash eng/test-fast.sh
./eng/package-update.sh --build-only --version 0.1.0
```

The second command signs and publishes to the **local development update
repository**; it does not publish a GitHub release. Choose a new version for each
build. Enable **Settings → Update channel → Local build testing** on a test server to use it.
GitHub publication is a [separate explicit step](docs/usage/application-updates.md).

Build artifacts live in `dist/`; private runtime state, VM disks, logs and test
captures live under `.build/`. Neither belongs in Git. Docker Hub images must use
Google's mirror as described in [repository rules](AGENTS.md).

The public project site and short guides live in [`website/`](website/README.md),
configured for Cloudflare Workers Static Assets at **xur.app**, without a Worker script. Release candidates build on every push
to `main` (Nightly) or `release` (Stable). Nightlies publish automatically after
all checks and builds pass; Stable requires maintainer approval in GitHub. See [release channels](docs/usage/application-updates.md).
Installer media is built only when manually requested and published separately.
The [release preparation checklist](docs/development/release-preparation.md)
tracks documentation and acceptance work for the next candidate.

## License

Xur is available under the [MIT License](LICENSE). Third-party software, fonts,
container images and model weights retain their own licenses; see
[licensing and notices](docs/licensing.md).
