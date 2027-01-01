# Repository rules

## Tooling

Prefer file-based C# apps run with `dotnet run path/to/app.cs` for new scripts
and developer tools. Avoid adding Python tooling when a .NET app can do the job.
Keep SDK bootstrapping usable on machines without .NET.

## Upstream updates

Do not add fixed version pins for third-party software unless the user explicitly
requests one. Use the upstream-supported latest or stable channel and resolve
release assets and checksums at installation time. Software updates must not
require a new Xur release. Preserve native update mechanisms, and keep installed
runtimes and update selections in persistent, user-writable storage so updates
survive restarts and container replacement. Keep required browser assets local
as described below.

## Container registries

Always pull Docker Hub images through Google's `mirror.gcr.io` cache. Use fully
qualified `mirror.gcr.io/library/<image>` or `mirror.gcr.io/<publisher>/<image>`
references in new recipes, Dockerfiles, tests and build commands.
Never add a silent fallback to Docker Hub: a cache miss must fail with a
clear error or be resolved by choosing an explicitly approved alternate registry.
Google caches public images; it is not a full clone and does not serve private Hub
repositories. GHCR, Quay and other explicit registries retain their own addresses.

The host and Fedora builder install `os/containers/99-xur-docker-hub.conf` to cover
legacy saved recipes and user Dockerfiles that still name Docker Hub. Keep this
mapping enabled for Podman, Buildah and Skopeo. Other builder tools must use the
explicit mirror references above. Do not bypass this rule to work around a miss.

## Offline web assets

HTML and Razor pages must serve JavaScript, stylesheets, fonts, icons and other
required assets locally. Do not reference CDNs or other remote asset URLs in
HTML, CSS or client scripts. The UI must remain usable without internet access.
Use LibMan (`libman.json`) to manage third-party browser libraries and restore
them during the build. Ship the restored assets and their license notices with
the app; keep generated library files under ignored `.build/` paths. External
navigation links and features that explicitly access online services may retain
their URLs, but must not be required to render or use the local UI.

## Interface design

For a new page or a redesign, use the latest upstream versions of Anthropic’s
[frontend-design](https://github.com/anthropics/skills/blob/main/skills/frontend-design/SKILL.md)
and [Taste](https://github.com/Leonxlnx/taste-skill/blob/main/skills/taste-skill/SKILL.md)
skills. Follow [Xur’s design system](docs/architecture/design-system.md)
and keep all required assets local.

Prepare the proposed UI in a separate preview. Test the main actions, keyboard
navigation and narrow-screen layout in a browser. Show matching desktop and
mobile screenshots of the current and proposed page using synthetic data.
For a new page, show the proposed views. Wait for the user to approve the
preview before applying the design unless they explicitly waive that step.

## Generated files and secrets

Keep build output, runtime state, test captures and private credentials in ignored
`.build/` or `dist/` paths. Generated evidence belongs in `.build/evidence/`, never
in source archives. Do not package, deploy, commit or push without the user's
instruction for that action.

## Screenshots

Track every screenshot used or published in `docs/screenshots.md`, including its
location, purpose, capture version/date and privacy review. Regenerated private
test screenshots can share a documented capture-family entry. Before each
release, review images affected by UI changes and update or retire stale images.

## Licensing

Original Xur code and documentation are MIT licensed under the root `LICENSE`.
Preserve third-party copyright and license notices. Do not relabel dependencies,
OS packages or model weights as MIT. Keep Xur’s license and `docs/licensing.md`
in shipped bundles, and the font’s OFL notice in the website output.

## Telemetry storage

Use the local VictoriaMetrics instance for numeric time-series history, including
hardware monitoring, network measurements and sampled benchmark telemetry. Extend
the shared `VictoriaMetrics` client/codec for new collectors; do not introduce
JSON history rewrites, bespoke compressed logs, Avro/Parquet histories or a second
time-series database. Keep full-resolution samples and full precision, use bounded
labels and RAM buffers, and make backend outages and dropped samples visible.
Preserve the buffered-write settings unless the task explicitly changes the
SSD-wear/durability tradeoff. Migrations must verify imported readings and make
them durable before marking completion; retain the original data for recovery.
Configuration, operational records, benchmark descriptions/results, application
logs, and robotics recordings/datasets remain in their appropriate document,
logging or dataset stores. Benchmarks must also keep a permanent, self-contained,
losslessly compressed result file with settings, responses, summary, context and
full sampled telemetry. These completed-run artifacts are an explicit exception
to the telemetry-only storage rule: they must remain readable independently of
VictoriaMetrics availability or retention, and must not be routinely rewritten
or automatically expired. Short-lived windows used only to compute live control
or diagnostic values can remain in memory; retained/graphable history uses
VictoriaMetrics. See `docs/development/telemetry.md` for the boundary,
service lifecycle, schema, retention and validation commands.
