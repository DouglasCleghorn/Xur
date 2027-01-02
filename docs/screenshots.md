# Screenshot and artwork register

- 2027-01-01. Private TV console review based on `b6bb192`. The preview in
  `.build/evidence/console-tv/index.html` and matching Chromium captures in
  `.build/evidence/console-tv/{current,scaled,proposed}-{1920,3840,390}.png`
  compare the original, larger text and proposed five-choice menu at 1080p,
  4K and 48 columns. The review sheet under `.taste-skill/look/` in the
  same directory uses these captures. These are simulated terminal frames
  with synthetic server, network, profile and account details. The QR
  encodes an example domain without credentials. Regenerate after changes
  to display scaling, status or navigation.

- 2027-01-01. Private t3os integration checks on `2fc692c` with the
  screen reader and dashboard changes. The grid and focus captures in
  `.build/evidence/t3os-screens/live/{grid,focus}-{1440,390}.png` check
  real frame sizes, agent labels, the cursor and responsive layout.
  Four isolated TigerVNC displays ran synthetic windows with test labels.
  No personal screens, credentials or appliance data appear. Regenerate
  after capture or dashboard changes.

- 2027-01-01. Workstations regression captures for the Moonlight Web
  changes on `2fc692c` in `.build/evidence/workstation-design/`.
  `{overview,expanded,display-dialog}-{1440,390,320}.png` verify launch
  placement, native pairing and display details. Synthetic users, GPU
  names and a dummy desktop image only. Keep private and regenerate
  after Workstations layout changes.

- 2027-01-01. Private t3os screen dashboard proposal on `2fc692c`.
  `.build/evidence/t3os-screens/{grid,focus}-{1440,390}.png` and the
  responsive checks in `.build/evidence/t3os-screens/.taste-skill/look/*.jpg`
  cover the new page and enlarged view. The inline preview and screenshots
  use four drawn desktops with synthetic tasks and display numbers. No
  personal screens, pairing data, accounts or host information are present.
  Regenerate if the preview or screen layout changes.

- 2027-01-01. Private Moonlight Web design preview based on `2fc692c`.
  The comparison in `.build/evidence/moonlight-web/review.html` uses
  `{current,proposed}-{1440,390,320}.png` from the same Workstations fixture.
  `viewer-{1440,390,844}.png` and `controls-{1440,390,320,844}.png` show
  the browser session and its controls in desktop, portrait and landscape
  layouts. The Chromium tests use the Moonlight Web 3.1.1 browser client
  with a local WebRTC test peer. The font and capture reviews are under
  `.build/evidence/moonlight-web/.taste-skill/look/{fonts,captures}/sources.jpg`.
  Privacy review found only synthetic accounts, hardware, profiles and a
  drawn desktop. No live screen, host address, credentials or personal
  files appear. Keep local and regenerate after changes to Workstations,
  the manager layout or the viewer.

- 2027-01-01. Private t3os design preview based on `edda023` and the
  uncommitted t3os page. The captures in
  `.build/evidence/t3os-preview/{before,after}-{1440,390}.png` show a
  running guest with an update available. The matching
  `{before,after}-install-{1440,390}.png` files show the first visit.
  The originals in `~/.t3/userdata/browser-artifacts/browser-screenshot-site-*.png`
  and the comparison use the same rendered Razor fixtures. The approved
  after views match the integrated page layout. Review used synthetic
  status, public versions and a dummy host. No private addresses, credentials,
  pairing tokens or user projects appear. Refresh after changes to t3os
  or the manager shell.

- 2027-01-01. Private Chromium captures of Settings → P2P and GPU Unlock
  on the GPU checks branch based on `6975240`. Files in
  `.build/evidence/gpu-checks/{ready,verified,busy,mixed,one,many,none}-*.png`
  and `.build/evidence/gpu-checks/.taste-skill/look/*.jpg` check the desktop
  and mobile layouts, direction selection, memory pressure and device counts
  from 320 to 1440 pixels. The local manager fixture replays EPYC measurements
  for verified and busy states and uses synthetic edge cases. Privacy review
  found GPU models, PCI addresses, rates and times only, with no credentials,
  host addresses, personal data or workload prompts. Keep local and regenerate
  when the checks or layout change.

- 2027-01-01. Refreshed private Chromium captures at `4783f9f` to check GPU
  assignment, workstation editing and seat selection after the MiniMax H3
  changes. Files in `.build/evidence/profile-editor/{existing,new,devices}-{1440,900,390,320}.png`
  and `.build/evidence/seats/{new,list,edit,conflict,attached,dialog}-{1440,900,390,320}.png`
  use synthetic accounts, hardware and profiles. Privacy review found no
  credentials, personal data or live model requests. Keep local and regenerate
  after changes to these controls.

- 2026-12-31 (Mountain time). Private post-reboot checks on Xur 26.12.019
  in `.build/evidence/os-reboots/xur-{epyc,255}.png`. The live Updates
  pages show Bazzite 45.20261228, its common stable image digest and each
  previous deployment. In the same directory, `xur-epyc-maintenance.png`
  shows the same image queued again after a local module rebuild.
  Browser originals are under
  `~/.t3/userdata/browser-artifacts/browser-screenshot-xur-*.png`.
  Reviewed all three captures for sharing with the operator. They show public
  image metadata and installed versions only. Host names are in the file
  names. Keep private and refresh after the next deployment.

- 2026-12-30. Private Updates captures from the working tree based on
  `dc19e6d`, with browser regression captures refreshed on `227cd6d`,
  on 2026-12-31 based on `2043ef2` and on 2027-01-01 based on `879a41f`.
  Screenshots from the local Blazor Server fixture in
  `.build/evidence/updates/*.png` cover installed versions with local packages,
  staging failures, the next boot, scheduling, logs and the tool list.
  `updates-low-boot.png` shows the low-space warning with a queued local change.
  Original browser captures are in
  `~/.t3/userdata/browser-artifacts/browser-screenshot-localhost-*.png`.
  The layout and font reviews in `.build/evidence/updates/.taste-skill/look/**/*.jpg`
  cover 320 to 1440 pixels. All use simulated agent data and public version
  labels. No host identifiers, private journal entries, credentials or user
  data appear. Keep local and refresh when the update controls or shell change.

- 2026-12-30. Local before and after comparison of the Links map on the
  working tree based on `dc19e6d`. The baseline shows the direct Links list
  before adding the map. `.build/evidence/links/topology/` contains
  `baseline-{1440,900,390,320}.png` from Chromium and
  `{before,after}-{1440,390}.png` from T3 Code's browser, also saved as
  `~/.t3/userdata/browser-artifacts/browser-screenshot-site-*.png` during
  capture. The comparison uses the same rendered fixtures at each width.
  All names, private addresses, desktops and round-trip times are synthetic.
  No invitation, owner account, certificate or live network data appears.
  Keep these captures private and regenerate after changes to the map.

- 2026-12-31. Regenerated private Chromium captures for direct server links
  and the model sharing grant on the working tree based on `83125cf`.
  Files under `.build/evidence/moonlight/` with names
  `{setup,accept,links,link-edit}-{1440,900,390,320}.png` and
  `{client,external,steam-link}-{1440,390}.png`
  cover invitation creation, acceptance, grants, expiry, removal and profile
  selection. These replace earlier Cluster captures. Only synthetic host names,
  addresses, devices and fixture invitation values appear. No owner credentials
  or real invitations are visible. Keep local and refresh when Links changes.

- 2026-12-30. Private Chromium captures for Seats on the working tree based
  on `07137bb` (initial checks on the identical tree at `03db32e`).
  `.build/evidence/seats/{new,list,edit,conflict,attached,dialog}-{1440,900,390,320}.png`
  cover the seat list, hardware editor, conflict feedback and profile picker.
  `.build/evidence/seats/.taste-skill/look/{seats,seats-edit}/*.jpg`
  cover layout and scrolling from 320 to 1440 pixels. Refreshed the control
  panel in `.build/fast/control-panel/{desktop,mobile}.png` and the streaming
  and workstation families in
  `.build/evidence/{moonlight,profile-editor,workstation-design}/*.png`.
  All use synthetic profiles, accounts, serials and devices. No personal
  information, real pairing codes or credentials appear. Keep local and
  refresh when profiles, seats or navigation change.

- 2026-12-30. Private captures on the working tree based on `1322d9b`.
  Chromium fixtures in
  `.build/evidence/moonlight/{setup,cluster,client,external,steam-link}-{1440,390}.png`
  check both standalone clients, cluster selection and the Steam Link launch
  option on desktop and mobile. Refreshed the profile and workstation
  regressions in `.build/evidence/{profile-editor,workstation-design}/*.png`.
  These use synthetic accounts, computers and devices. Offline VM captures
  in `.build/evidence/steam-link/{virtual-display,other-display,keyboard,gamepad}.png`
  show Steam Link 1.4.5.326 on the selected virtual GPU, the untouched first
  display and keyboard and controller navigation to the computer picker. Review found no
  personal data, pairing codes or credentials. Keep these local and refresh
  after profile or direct display changes.

- 2026-12-30. Private Chromium captures on the working tree based on `dbfb3d2`
  in `.build/evidence/moonlight/{setup,cluster,client,external}-{1440,390}.png`
  check cluster discovery, standalone client setup and external servers at
  desktop and phone widths. The previous receiving workstation card family
  (`workstation-*.png`) is retired. Refreshed the control panel, profile editor
  and hosting workstation regression families listed below. All fixtures use
  synthetic hosts, accounts and devices. No real credentials or invitation
  secrets appear. Keep these local and refresh after profile or cluster changes.

- 2026-12-28. Private Chromium captures on the working tree based on `dbfb3d2`
  in `.build/evidence/moonlight/{setup,cluster,client,external,workstation}-{1440,390}.png`
  check cluster availability, Moonlight profile targets and the receiving
  workstation. Related regressions cover navigation in
  `.build/fast/control-panel/{desktop,mobile}.png`, profile forms in
  `.build/evidence/profile-editor/*.png` and host controls in
  `.build/evidence/workstation-design/*.png`. These use synthetic machines,
  profiles, addresses and users. The cluster captures precede invitation
  creation and contain no real invitations or authentication data. Keep local
  and refresh after navigation, workstation, profile or cluster UI changes.

- 2026-12-19. The working trees based on `cd29e54` and `79b249c` refreshed the private
  `.build/evidence/storage-dashboard/*.png` and `.build/evidence/files-grid/*.png`
  capture families while testing live folder sizes, SMB link recovery and
  optional verification in the Files picker. These local regression captures use
  synthetic paths, users, shares and storage readings. Keep them private
  and refresh them when Files changes.

- 2026-12-19. The control panel regression test on the working tree based on
  `cd29e54` captured `.build/evidence/gpu-monitoring/{desktop,mobile}.png`.
  These private images check the home page layout and navigation to Monitoring.
  The profile names, workload, displays and PCI address are synthetic. Review
  found no personal data or credentials. Keep the images local.

- 2026-12-19. The private Home captures at `.build/fast/control-panel/desktop.png`
  and `.build/fast/control-panel/mobile.png` show the Unsloth Studio launcher
  below the heading on `cd29e54` and after rebasing onto `25cd9fc`. The related
  `.build/evidence/unsloth-home/.taste-skill/look/` captures check the running
  and setup states at 320 to 1440 pixels. All profiles, displays and Studio
  connections are synthetic. No credentials or live hostnames appear.
  Keep these captures local and refresh them when the launcher changes.

- 2026-12-18. Private captures in `.build/evidence/storage-dashboard/file-picker-*.png`
  check the Files destination picker and SMB navigation at 320 to 1440 pixels.
  The first captures used `1a19378` as the base. We refreshed them against
  `caa4bfd` when adding symbolic link moves. The related
  `.build/evidence/storage-dashboard/*.png` and `.build/evidence/files-grid/*.png`
  regression captures check drive selection, navigation and menus. All paths,
  share names, workloads and users are synthetic. Keep these captures local
  and refresh them when file controls change.

- 2026-12-17. The working tree based on `d7e5143` refreshed the private
  `.build/evidence/storage-dashboard/*.png` family, including
  `shared-drive-*.png` at five widths from 320 to 1440 pixels. These check
  drive protection and workload approval in the move review. The paths,
  identifiers, workloads and accounts are synthetic. Keep these captures local.

- 2026-12-17. The working tree at `e342b7f` refreshed the private
  `.build/evidence/storage-dashboard/*.png` family at five widths from 320
  to 1440 pixels. The move review shows the restart checkbox, active profile
  and service status. All workload names, paths, drives and accounts are
  synthetic. Keep the captures local and refresh them with the controls.

- 2026-12-17. The working tree based on `0fa1748` refreshed the private
  `.build/evidence/storage-dashboard/*.png` captures at 320 through 1440 pixels
  to check the container storage setting in Defaults and its link in Categories.
  The fixtures use synthetic storage, accounts and paths. Keep these captures
  local and refresh them when the controls change.

- 2026-12-12. The working tree based on `a3e728a` refreshed the private
  `.build/evidence/storage-dashboard/*.png` family at five widths from 320 to
  1440 pixels. The Models tab includes external weights, a cache and an
  unmounted drive to check deletion and Move to Xur availability alongside
  storage transfers.
  All paths, models, drive information and accounts are synthetic. Keep these
  captures local and regenerate when the affected controls change.

- 2026-12-12. Private browser test captures for the Interactive Server changes
  on `a3e728a` are under `.build/evidence/live/ui/`. The `fast/` and `evidence/`
  subdirectories cover Updates, control panel, endpoints, Model Lab, files,
  storage and Wi-Fi at desktop and mobile widths. The tests use synthetic
  workloads, paths, addresses and sign-in data. The Wi-Fi fixture clears its
  test password before capture. Keep these files local and regenerate them
  when the affected views change.

- 2026-12-12. Private Models tab captures from the working tree based on
  `a3e728a` are under `.build/evidence/model-ui/`. The desktop and phone
  screenshots `publisher-avatars-rounded-1280.png` and
  `publisher-avatars-rounded-390.png` show centered Qwen, DeepSeek and
  Meta Llama logos and the local model cube. They supersede the circular
  design in `publisher-avatars.png`. Privacy review confirmed sample storage
  paths and public publisher artwork with no credentials, private hostnames
  or user identifiers. Keep the captures local and regenerate them when
  model rows or avatar handling change.

- 2026-12-12. The private T3 conversation about network share capacity
  contains desktop and phone previews of an inline usage chart. They show
  the share's display name and live space readings from an unspecified
  appliance version. Privacy review found no credentials, IDs or mount paths.
  Keep these previews in the conversation.

- 2026-12-12. Private Storage manager captures from working trees based on
  `a3e728a` and `ce36675` are in `.build/evidence/storage-dashboard/*.png`.
  The Overview, Shares, Hosted here and Files views check capacity, free
  space, low-space filtering, disconnected shares and matching icon colors
  at widths from 320 to 1440 pixels. The related Files regression captures
  are in `.build/evidence/files-grid/*.png`. Privacy review confirmed
  synthetic paths, accounts, addresses and usage figures. Keep these test
  captures local and regenerate after layout changes.

- On 2026-12-12 we reviewed `image.png` in the private T3 conversation about
  profile switch performance. The Profiles page capture shows repeated update
  requests in the DevTools Network panel. The capture date and installed
  version are unknown. It shows a partial private hostname. Keep the image
  in the private conversation.

- 2026-12-12. The working tree based on `3bbe0eb` refreshed the private
  `.build/evidence/storage-dashboard/*.png` and `.build/evidence/files-grid/*.png`
  capture families. They cover the storage tabs from 320 to 1440 pixels,
  including model transfers, share connections and hosting, disk filters,
  scheduled TRIM and inherited destinations. The Settings and Storage
  regression captures are in `.build/fast/control-panel/{settings,storage}-*.png`.
  Privacy review confirmed synthetic models, file paths, timer values, profile
  names and network addresses. No live credentials or host data appear.
  Keep these captures local and regenerate when the affected controls change.

- 2026-12-11. Private Files tab captures from the working tree based on
  `3bbe0eb` cover desktop and phone navigation, shared filesystems, item
  details, sorting by allocated size and the Change drive shortcut.
  The files are under `.build/evidence/files-grid/{files,storage,details}-*.png`
  and `.build/evidence/storage-dashboard/{files,folder}-*.png`. Privacy review
  confirmed the drives, file names, users and paths are synthetic. Regenerate
  after Files layout or menu changes. Keep these test captures out of releases.

- 2026-12-11. The private T3 attachment named `image.png`
  (`image_b34f3110-dff9-4328-bb34-3019d188d983`) supplied the design reference
  for the Storage capacity strip and drive comparison. The original capture
  date and version are unknown. It contains a presenter, browser tabs, private
  host details and storage readings. Keep it in the conversation only.

- 2026-12-11. Private Storage manager test captures from the working tree
  based on `3bbe0eb` live under `.build/evidence/storage-dashboard/*.png`.
  They cover the eight manager tabs, low-space and category filters, scheduled
  TRIM details and move review at desktop, tablet and phone widths. The Files,
  Settings and Storage regression captures under `.build/fast/control-panel/`
  also use synthetic fixtures. Privacy review covers invented paths, capacities,
  shares, model names and profiles. No live files, credentials or user accounts
  appear. Regenerate after navigation or layout changes.

- 2026-12-10: The two private T3 attachments named `image.png`
  (`image_30a99ce7-ddee-46a8-a4a1-d1cc4f3beaa4` and
  `image_0ee0548e-6ca4-4028-b5fa-c8c8973cafd7`) show the BF16 and FP8
  Qwen4 workload editors used to design the n-gram and download location
  controls. The capture date and installed build were unspecified. The images
  contain live GPU assignments, network storage identifiers and an appliance
  address. Keep both in the private conversation.

- 2026-11-23: T3 Code GitHub CLI sign-in, working tree based on `372413b`.
  Private validation captures in `.build/evidence/t3-gh-auth/` include
  `sign-in.png`, `device-code.png`, `connected.png`, and `mobile-device-code.png`.
  These crops show the rendered setup section at desktop and phone widths.
  Privacy review found only fixture state and the inert sample code DEMO-CODE.
  Regenerate after changes to GitHub CLI setup.

- 2026-11-23: Seven-page before-and-after design review of the working tree based on
  `372413b`. Private captures under `.build/evidence/design-review/pairs/` use
  `{storage,files,network-shares,unsloth,models,t3-code,home}-{mobile,desktop}-{before,after}.png`.
  The associated working contact sheet is `contact.jpg`. The gallery compares
  initial viewports at 390 × 844 and 1280 × 800. Before images use rendered
  Razor fixtures with synthetic API responses. After images use static design
  proposals for the same states. Privacy reviewed for synthetic paths, file
  names, capacities and model IDs. No live accounts or appliance data.

- 2026-11-23: Mobile comparison of the working tree and proposed layouts based on
  `372413b`. Six private 390 × 844 screenshots in `.build/evidence/design-review/`
  use `{t3,models,control-panel}-mobile-{current,proposed}.png`. Purpose: compare
  first-screen actions and model storage visibility. Privacy review: local fixtures
  and synthetic workload, account and share states only. Not distributed.

- 2026-11-23: UI review proposals for the checkout based on `372413b`.
  Private screenshots under `.build/evidence/design-review/` are `control-panel.png`,
  `models.png` and `t3.png`. These illustrate proposed layouts with synthetic
  workload names, storage paths, capacities and connection states. Privacy
  review: no live appliance data, credentials or personal information.

- 2026-11-14: Regenerated the private Files grid capture family under
  `.build/evidence/files-grid/files-{1440,390}.png` and
  `storage-{1440,390}.png`, from the working tree based on `372413b`.
  Purpose: regression checks for storage folder links and mount resolution,
  alongside existing responsive file navigation and usage views. Privacy review:
  synthetic paths, capacities and file names only; no live files or credentials.
  Supersedes the 2026-10-31 Files capture family. Not published or shipped.

- 2026-10-31: Retired the connection controls shown in the T3 Code validation
  families dated 2026-10-17, 2026-10-21 and 2026-10-24 below. The page now guides
  users to pair the installed app using Copy link or the QR code; the browser
  launch buttons have been removed. Recapture the connection section before
  using those images for release documentation. No new screenshots captured.

- 2026-10-31: Reviewed private user attachment
  `/home/doug/.t3/userdata/attachments/a0014a2b-5b10-44ae-8785-e5ae42692897-7cbff784-76fc-4220-840e-6fa90fa9973d.png`
  as the Files disk-usage correction reference. Capture version unspecified;
  shows filesystem capacity repeated for bind mounts and subvolumes. Privacy
  review: contains live device names, mount paths and a filesystem UUID; keep
  private and exclude from shipped assets.

- 2026-10-31: Refreshed the private Files grid capture family from the working
  tree based on `86c3f64`: `.build/evidence/files-grid/files-{1440,390}.png`
  and `storage-{1440,390}.png` in the same directory. Purpose: validate file menus,
  allocated storage usage, largest-first sorting, usage bars, navigation links and responsive
  layouts. Privacy review: synthetic paths, capacities and folder contents only;
  no live host files, account details or credentials. Not published or shipped.
  Supersedes the 2026-09-20 family below; regenerate after Files UI changes.

- 2026-10-23: Storage location/migration controls validated on desktop and at
  390 pixels, on the working tree based on `6c0c68d`.
  Rendered fixtures and the local API test server live under
  `.build/evidence/storage-ui/`; shared-browser snapshots are transient.
  Purpose: default/override selection, unload–move–reload ordering and responsive
  controls. Privacy review: synthetic drives, profile IDs and data only; no live
  host screenshots or credentials. This refreshes the Storage validation family
  below; regenerate after storage controls change. Not a release screenshot.

- 2026-10-18: Private unified Storage table validation family from the working
  tree based on `0bfe51e`. Rendered fixtures live under
  `.build/evidence/storage-ui/`; T3 collaborative-browser snapshots remain
  transient in this session. Purpose: check disk/mount grouping, endurance
  percentages and unavailable remaining-byte budgets, unknown values, expanded mount paths,
  and desktop/390-pixel phone layouts. Privacy review: synthetic devices and
  capacities only, no live host data or credentials. Regenerate after Storage
  layout or endurance-display changes; these are not release screenshots.

- 2026-10-17: Private telemetry-format benchmark preview family, generated by
  T3 `html_preview` from `.build/evidence/telemetry-format-benchmark/report.html`
  and `report-victoriametrics.html` in the same directory
  on the working tree based on `0bfe51e`. Screenshots remain transient in this
  T3 session; the reproducible report and measurements are ignored evidence.
  Purpose: check the desktop and phone comparison charts for Avro, W3C-style
  text with Zstd compression, and VictoriaMetrics. Privacy review: deterministic synthetic GPU
  readings only; no live telemetry, credentials or personal information.
  These are benchmark illustrations, not application UI or release screenshots.
  Regenerate if the benchmark data or report changes.

- 2026-10-21: Regenerated the private profile-editor fixture family under
  `.build/evidence/profile-editor/` (`existing`, `new`, and `devices` at 1440,
  900, 390 and 320 CSS pixels), based on `5430839` plus the GPU-clear fix.
  Purpose: verify mouse/touch picker behavior, cleared GPU selections and
  default allocation after workload changes. Privacy review: synthetic profiles,
  device IDs and local fixture users only; no real credentials or host data.
  These captures are test evidence, not publication assets. Refresh after profile
  editor UI changes. CI may regenerate this same family from synthetic fixtures.

- 2026-10-24: T3 Code install-first validation family from the working tree
  based on `70baaad`. Transient collaborative-browser snapshots remain in this
  T3 session; rendered fixtures are under `.build/evidence/t3-ui/`.
  Purpose: check the minimal install prompt at desktop and 390-pixel phone
  widths, installation retry/reload, and revealing connection/account controls
  after installation. Refreshed for the independent Auto-run control, its saved
  disabled state after page reload, and re-enable at phone width. Privacy review:
  synthetic install jobs and accounts only;
  no real credentials, project data or host details. Not published or shipped.
  Supersedes the initial/preparation views in the older T3 families below.

- 2026-10-21: T3 Code account/model setup validation family from the working tree
  based on `edfb6f1`. Private captures are
  `.build/evidence/t3-ui/setup-{desktop,mobile}.png`, with related transient
  collaborative-browser snapshots in this T3 session. Purpose: review the real
  Razor page at 1280 and 390 CSS pixels, subscription sign-in controls and local
  model selection. Privacy review: synthetic account states, model IDs, storage
  IDs and nonfunctional fixture sign-in codes only; no real provider credentials,
  project contents or personal data. Browser metadata may show loopback addresses.
  Not published or shipped. Regenerate after T3 setup or navigation changes;
  the 2026-10-17 family below predates the account and model sections.

- 2026-10-17: T3 Code connection-page validation family from the working tree
  based on `d217097`. Rendered fixtures are private under
  `.build/evidence/t3-code/`; transient collaborative-browser snapshots remain
  in this T3 session, not published or added to source. Purpose: check desktop
  and 390-pixel phone layouts, pairing controls and the local QR presentation.
  Privacy review: synthetic workload/volume identities and a nonfunctional
  `fixture-only` pairing link; no provider credentials or project contents.
  Refresh after changes to the T3 Code page or navigation.

- 2026-10-12: Reviewed private user screenshot
  `/home/doug/.t3/userdata/attachments/59018970-2da7-4e1c-bed1-1e03ee2d1386-68a41712-9703-4c1b-a455-af3cda22c5f2.png`.
  Shows a failed hand-guided setup and contradictory static “Torque off” badge.
  Used to correct live torque status and failure diagnostics; not shipped.
  No faces, host address, credentials or motor measurements visible.


- 2026-10-11: Replaced the illustrative calibration SVG with the unmodified
  Hugging Face follower middle-position photograph at
  `containers/robot/wwwroot/reference/so101-follower-middle.webp` (1536×2048).
  Used by both arm-reference steps on `/robot/calibrate`, linked to its full-size
  local copy. Caption and instructions identify this as an arm-posture reference;
  the gripper must be positioned separately at mid travel, not copied from the
  photograph. Source: Hugging Face documentation-images, revision
  `e0f0921e0c4341dcb41873906046d10ad08e2410`, `lerobot/follower_middle.webp`,
  as used by its SO-101 assembly calibration guide. CC BY-NC-SA 4.0; attribution
  and full license accompany the image. Privacy review: public documentation
  photo, robot on a plain table, a supporting fingertip; no faces, credentials,
  host information or identifying text. No crop, mirroring or retouching.
  Review if the supported arm hardware or reference-pose convention changes.


- 2026-10-11: Faster XLeRobot MuJoCo emote review family in
  `.build/evidence/xlerobot-emotes/20261011T200600621640Z/`, including each
  `*-<arm>/preview.gif`, `preview.mp4`, exported `*-fast.xuremot` video and
  `review-fast-*.png` timing/contact sheets. Generated from the pinned upstream
  model with 100 Hz commands and 25 Hz renders, durations 2.68–3.40 seconds.
  Purpose: review actual faster simulated motion and the dedicated Emotes page.
  Privacy review: synthetic robot geometry only, no people, live camera images,
  credentials or personal data. These replace the slow 22–25 second candidates
  for current emote review; earlier originals remain private historical evidence.
  Regenerate when gesture poses, timing, model, camera or renderer changes.

- 2026-10-11: Upstream XLeRobot MuJoCo emote recording/render family under
  `.build/evidence/xlerobot-emotes/<run>/<gesture>-<arm>/preview.gif` and
  `preview.mp4`, including the same MP4 bytes in exported `.xuremot` bundles
  and the `/robot` imported-video library. Extracted `review-*.png` frames and
  contact sheets remain in the same ignored evidence family.
  Purpose: inspect Wave, Welcome, Celebrate, Curious and Point simulation
  recordings made by `eng/xlerobot-record-emotes.py`, outside the robot app.
  Source model: XLeRobot `b017b5e6354bd9f61f4247a920c72622ca0aade0`, MuJoCo
  3.3.0, with base/wheel/head equality constraints recorded in each manifest.
  Final 22–25 second candidates were captured on 2026-10-11 in runs
  `20261011T191701838152Z` (five right-arm gestures) and
  `20261011T191946273534Z` (five left-arm gestures). MP4s retain 5 Hz pose
  sampling with 10 Hz encoded timing; preview frames come from simulated
  feedback. Reviewed `review-wave-timing.png` and `review-left-poses.png`
  cover movement stages and the mirrored poses. Earlier 16/40 second iterations
  are superseded for gesture review.
  Privacy review: synthetic robot meshes and an empty simulated scene only;
  no real cameras, people, credentials or user files. Upstream model/license
  provenance is retained. Regenerate after model, gesture or renderer changes.
  Earlier embedded gesture and practice-setup UI validations below are retired;
  the robot app now has hardware-only calibration and no embedded simulator.

- 2026-10-11: Guided robot setup validation on xur-255, using the private
  `guided-00b52dfe534f` development image (base commit `3f5cb0a` plus the emote
  and guided-setup changes). The T3 browser completed the simulated reference,
  range and review flow, previewed Wave, checked hardware confirmation gates,
  and checked layout at 1280, 390 and 320 px. Snapshot capture returned a client
  error on two attempts, so no screenshots were captured or published for this
  follow-up. Non-image assertions are in `.build/evidence/robot-emotes-live/`.
  A range-accumulation correction was subsequently installed as
  `guided-df8cb3a4634d`; its final simulated phase/range checks used the private
  app socket after the desktop preview disconnected. No additional images
  were captured.
  Privacy review: synthetic encoder/gesture state and app controls only; no
  live camera images or credentials were captured. Earlier dashboard/setup
  captures show older navigation and should be regenerated before release.

- 2026-10-11: Private camera-mode modal review family under
  `.build/evidence/robot-camera-modes/`, with `desktop.png` (1280×800),
  `mobile.png` (390×844), and preliminary `mobile-initial.png` and
  `desktop-initial-retired.png`. Original collaborative-browser captures are
  under `/home/doug/.t3/userdata/browser-artifacts/` with names
  `browser-screenshot-192-168-0-134-mv47{a557,ahpq,cnkh,d3k3}-*.png`.
  Captured from actual working-tree dashboard assets based on `3b93628`, using
  synthetic head, hand and infrared driver reports. Purpose: review mode tables,
  responsive layout and the modal's close/E-stop controls. The initial desktop
  capture had a blank modal paint and is retired; final captures supersede the
  preliminary pair. Privacy review: all four images inspected; fixture device
  paths and empty camera views only, with no people, credentials or live hardware
  imagery. Browser metadata includes a private local preview address; keep these
  captures ignored and private. Refresh after camera-mode modal/layout changes.

- 2026-10-11 UTC (2026-10-10 MDT): Private derived segmentation diagnostic
  family `.build/evidence/robot-segmentation-prototype-20261010/` and
  `.build/evidence/robot-segmentation-motion-20261010/`, including
  head/hand mask PNGs, candidate overlays and composite JPEGs. Derived from the
  registered calibration-resumption frames, using a local CPU SAM 2.1 Hiera
  tiny prototype at code revision `2b90b9f5ceec907a1c18123530e92e794ad901a4`;
  checkpoint SHA-256 is retained in the ignored provenance receipt. Purpose:
  compare explicit point/box prompts with automatic mask proposals, without
  CAD, tag decoding, colour filters or motor access. This is an unshipped
  prototype, not a trained joint-pose estimator. Privacy review: reviewed head
  composite and source head/hand frames show robot, tray, wall/floor and nearby
  furnishings; an unidentifying partial hand may appear at an edge. No
  identifiable people, credentials or private documents were found.
  The motion extension contains before/displaced arm and finger overlays plus
  background-compensated luminance residual views from the registered attended
  motor captures (`run-09`, `run-10`, `run-13`, `run-15`) and zero-count
  `run-04` control. Its purpose is offline region/joint correspondence evidence;
  `mask-provenance.json` records source/mask hashes and prompt coordinates, and
  `motion-result.json` records software capture times and encoder brackets.
  Reviewed the shoulder-pan head and hand overlays: robot, tray, room surfaces
  and a possible partial hand at an image edge; no identifiable people,
  credentials or readable private documents. No new live captures were made.
  Keep all source/derived images and model assets private and outside source
  archives. Review individual images before publication; regenerate after
  model, prompt, capture mode or source-image changes.

- 2026-10-10: Private calibration-resumption capture family under
  `.build/evidence/calibration-resume-20261010/`, including stationary head/hand
  JPEGs, cold/warmed grayscale infrared PNGs, motor snapshots and classical
  registration summaries. The associated attended tilt captures are in
  `.build/evidence/robot-camera-mount-discovery-20261010/resume-head-tilt-*/`.
  Captured on xur-255 after 23:48 UTC with host 26.10.034 and robotics source
  `d025ad95ff6f993c4d44f8b6b1ac30dd89f07c76`. Purpose: assess arm/base coverage
  while resuming marker-independent calibration preparation. Seven bounded head
  tilt tests issued small positional commands with the operator beside motor
  power; one attempt was blocked by the ownership lease before motion. The
  stationary snapshots and infrared captures issued no motor commands.
  Privacy review: inspected head, hand and warmed infrared frames show robot
  hardware, tray, floor/wall and nearby furnishings; an unidentifying partial
  hand may appear at an edge. No credentials or readable private documents
  were found. Keep this family ignored and private, outside
  source archives. Review individual images before publication and regenerate
  after camera mounting, capture mode, lighting or physical pose changes.

- 2026-10-10: Phone setup capture family under
  `.build/evidence/website-setup/`: `phone-{sign-in,account,profile,home}.png`,
  generated Razor HTML in `fixtures/`, and local guide browser previews.
  Actual Xur components from the working tree based on `21feb9e`, with
  synthetic documentation fixtures and a Chromium 390×844 phone viewport in
  the collaborative browser; no physical phone or native Safari capture.
  Purpose: illustrate first sign-in, administrator creation, profile editing
  and loading for `/guides/setup/`. Privacy review: all four selected captures
  visually reviewed; account/code inputs are empty (ABC-DEF is the existing
  placeholder), hardware and profiles are synthetic, and no private host,
  account, password, prompt, file path or QR code appears in image pixels.
  The preliminary profile capture with Home highlighted is superseded by the
  corrected Profiles-navigation capture. Original T3 snapshots remain private
  in the browser-artifacts capture family; their metadata includes the local
  preview address. Only the four reviewed, metadata-free JPEGs listed below
  are website assets. Regenerate after login, account, profile, Home or shared
  mobile-navigation changes.

- 2026-10-10: Responsive website regression family in
  `.build/evidence/website/`, including `home`, `guide`, `guides-setup` and
  other named guide/download pages at 1440, 768, 390 and 320 px as applicable,
  with `accessibility.json` for all ten pages at 1440 and 390 px. Working tree
  based on `21feb9e` plus the phone setup guide. Privacy review: static site
  text and reviewed synthetic documentation images only, no live credentials,
  accounts or host data injected. Private test evidence; not publication assets.
  This replaces `.build/website/` as the site-test evidence location. Refresh
  when site content, navigation, screenshots or responsive layout changes.

- 2026-10-11: Persisted Compute resource-profile and removal design family under
  `.build/evidence/persisted-compute/design-review/2026-10-11/`. T3 collaborative
  browser captures of the revised synthetic prototype, source base `d025ad9`
  plus the working design. Includes desktop effective resources, profile-change
  previews at desktop/320 px, mobile overview, explicit data-removal choices,
  and intermediate review images. Purpose: review defaults versus active-profile
  overrides, restart disclosure, Off-service resource changes and keep/delete/
  cancel choices. Privacy review: synthetic services, readings and HTTPS names;
  no credentials, user data, real GPU measurements or robot imagery. Keep private
  and ignored; native browser metadata may identify the development host.
  This family supersedes the earlier overview for resource-profile design;
  neither family validates application runtime behavior. Regenerate when these
  controls change and replace prototype images before any release use.

- 2026-10-10: Persisted Compute design review capture family under
  `.build/evidence/persisted-compute/design-review/`, including initial desktop
  and mobile renders, an initial browser connection-error capture, and revised
  responsive/editor/state captures. T3 collaborative browser renders of the
  interactive prototype in `.build/evidence/persisted-compute/design/`, based on
  `d025ad9` plus the working design; no implemented application version.
  Purpose: review service rows, lifecycle controls, RAM/VRAM attribution, easy
  HTTPS settings, keyboard interaction and narrow layouts. Privacy review:
  synthetic service names and readings only; no credentials, personal files,
  live container data or robot imagery. Browser metadata may identify the
  development host. Keep these private, ignored design evidence. The initial
  error image is connection troubleshooting evidence, not UI acceptance.
  Regenerate after layout or behavior changes; do not use prototype captures
  as evidence of implemented runtime behavior or as release screenshots.

- 2026-10-10: Attended camera-mount motor identification capture family under
  `.build/evidence/robot-camera-mount-discovery-20261010/`, with per-test
  `head/hand-{ready,before,displaced,after}.jpg` and matching motor feedback.
  Captured on xur-255 around 17:11 UTC onward with Xur 26.10.032 and deployed
  robot image from `bd2f18c`; the source private diagnostic matched SHA-256
  `35f85071ced3a303fe7bd8477a89419bad93d8d23fd0a0c65badbb2cce24ec58`.
  Purpose: compare global image movement with individual bounded joint tests
  using classical registration, without a trained pose model or tag detector.
  These tests can issue small arm/head motor commands while the operator is
  beside the robot; the mobile base remains stationary. The family also includes
  an independently timestamped stationary baseline without motor writes.
  Privacy review: head/hand after-tilt and stationary after frames inspected;
  robot, tray, floor, wall and room furnishings are visible, with no people or
  credentials in those reviewed frames. Other scored frames remain private
  within this capture family and require review before publication. Keep all
  captures ignored/private and exclude them from source archives. Regenerate
  after changes to camera mounts, motor binding, capture mode or test protocol.

- 2026-10-10: Private stationary head-camera comparison under
  `.build/evidence/calibration-ir-20261010/` (`head-ir.png`, 640×480 grayscale,
  and `head-rgb.png`, 1920×1080 colour), captured at approximately 12:24 UTC
  on xur-255 running host 26.10.032 and robot source `bd2f18c`.
  Purpose: check whether the infrared interface can see the arms and compare
  its coverage and contrast with the colour interface. IR shows both arms
  and grippers but the printed patterns have little contrast; RGB is well lit
  and shows much of both arms, with some lower links outside the frame.
  Camera-only FFmpeg captures issued no motor commands or configuration writes.
  Privacy review: private room/furnishings and robot hardware, no people or
  credentials visible. Keep ignored/private; these are diagnostic evidence,
  not release artwork. Reassess after lighting, camera or robot pose changes.

- 2026-10-09: Private read-only Lenovo RGB diagnostic capture family under
  `.build/evidence/calibration-rgb/`, captured on xur-255 using host 26.10.031
  and robot image source `55c5f1b`. Purpose: assess head-camera coverage after
  identifying that its saved by-id alias resolves to the grayscale infrared
  interface, while the colour capture interface has a distinct by-path alias.
  Capture at 18:13:53 UTC returned 1920×1080 colour pixels and decoded tags 00
  and 01 together, with tag 02 partly below the frame. No motor commands or
  calibration receipts are involved. Privacy review: robot hardware and
  private room/furnishings, with no people or credentials visible; keep this
  family ignored/private. These frames are hardware evidence, not UI
  screenshots or release artwork.

- 2026-10-09: Source review for the measured camera/tag setup panel and metric
  AprilTag JSON display, based on `a8c5a52` plus the isolated metrology prototype.
  The earlier private robot dashboard/setup/AprilTags captures remain retired
  as current UI acceptance evidence and require regeneration before release
  reuse. Actual local setup assets passed synthetic browser checks at 1440,
  390 and 320 px, including the blank template, authenticated API helper,
  save/clear flow and horizontal overflow. Synthetic API proof uses numeric
  observations only; no new screenshots or live camera frames were captured,
  used or published for this change.

- 2026-10-09: Private stationary calibration-coverage capture family under
  `.build/evidence/calibration-current/`: head/hand JPEGs extracted from the
  read-only app observation and the later `head-markers.jpg`/`hand-markers.jpg`
  with copyable marker data. Captured from xur-255 at 17:27 and 17:30 UTC,
  host 26.10.030 and
  robotics image source revision `a080b9de0cf3dc7d6e33887374491c5d6a858c60`.
  Purpose: assess current camera visibility before implementing metric marker
  poses or joint calibration. The head view is almost entirely black and
  returned 640×480 even when full resolution was requested. The 1920×1080
  hand view reads tag 01 in all three frames, showing fingers, tray edge and
  room without shoulder/elbow references. The cameras share no visible tag.
  No motor writes or movement commands were issued. Privacy review: private
  room, furnishings and robot hardware, with no people or credentials visible.
  Keep ignored/private; these are hardware evidence, not publication assets.
  Reassess after camera exposure, cover, mounting, marker or robot pose changes.

- 2026-10-09: The October 8 robot dashboard UI capture families below are retired
  as current acceptance evidence after setup/navigation and runtime ownership
  moved into the proxied robotics container. Their historical privacy reviews
  remain valid; keep the images private. Regenerate dashboard, setup, AprilTags
  and controller views against the combined app before publishing new UI images.
  No new screenshot was captured for this source change.

- 2026-10-08: Deployed robot dashboard acceptance capture family under
  `.build/evidence/robot-web/live/`, covering dashboard cameras/motor details,
  E-stop/reset, the AprilTag overlay and controller instructions on xur-255.
  Capture-specific bundle version, source commit, timestamp and privacy review
  belong in the ignored `receipt.json` beside the images. Purpose: validate the
  published container through Xur's authenticated proxy at desktop/mobile sizes.
  Treat live room/camera imagery as private; review every used capture for people,
  credentials and personal files. Do not publish these images. Regenerate after
  camera, marker, navigation, dashboard or emergency-stop behavior changes.

- 2026-10-08: Robot dashboard review family under `.build/robot/preview/`
  and `.build/evidence/robot-web/`, using the working tree based on `322b687`.
  The local Native AOT preview replays the already registered private head/hand
  marker captures and the 03:08 UTC motor profile. Purpose: review the dashboard,
  tag overlay and copyable data without live hardware access. All views are
  explicitly marked as saved evidence; no motor commands are issued. Privacy
  review: the reused captures contain room furnishings and robot hardware,
  without faces or credentials. Keep ignored/private. A shared-browser snapshot
  on October 8 at 21:57 MDT returned only a blank Chromium error page with an
  Electron renderer error; it is not an application screenshot and was not saved.
  Reassess after camera, layout, mounting or pose changes.

- 2026-10-08: Private motor-identification camera evidence family under
  `.build/evidence/robotics-motor-identification/`, including initial/clear
  head/hand JPEGs, per-test `ready`, `before`, `displaced`, `after` JPEGs and
  copies under `captures/{UTC-timestamp}-{selection}/`. Captured from xur-255
  during attended diagnostic tests from 20:26–21:04 MDT, using the working tree
  based on `322b687` and the pinned robotics tools image plus diagnostic scripts.
  Purpose: correlate single-motor encoder feedback with arm/tag/head/gripper
  responses and record aborted checks. Some tests issued small, capped arm/head
  commands; no wheel motion commands. Privacy review: private room, furniture,
  flooring, electrical outlet, robot hardware and the operator's hands during
  label adjustment; no faces or credentials visible in reviewed captures.
  Keep ignored/private. A hand obscures/moves tag 02 during the right-wrist
  test, so those images do not independently verify that axis. Tag 02 was later
  moved partly outside the head view. Reassess after marker/pose/camera changes.

- 2026-10-08: Live marker adapter/API evidence family under
  `.build/evidence/robotics-marker-survey/live-api/`: `head-markers.jpg`,
  `hand-markers.jpg` and the same JPEGs in `.build/captures/{job}/`.
  Captured at 20:03 MDT through the updated CPU robotics tools container and
  validated/served by the working-tree .NET task API based on `322b687`.
  Only camera devices were passed into the capture container; no motor commands.
  Purpose: verify the container's live three-frame detections, report persistence
  and image retrieval. Head reads 00/01/02; hand reads 01 in all three frames.
  Privacy review: private room, furniture, flooring, electrical outlet and robot
  hardware; no people or credentials visible. Keep ignored and private. The
  previews under `ui/` are test renders using these saved results, not a deployed
  robot-control page. Reassess after mounting, lighting, camera or pose changes.

- 2026-10-08: Private arm-tag assessment capture family under
  `.build/evidence/robotics-marker-survey/`: `head-initial.jpg`,
  `hand-initial.jpg`, their grayscale inputs, `head-repeat.pgmstream`,
  `hand-repeat.pgmstream` and extracted `analysis/frames/*.pgm`.
  Stationary 1920×1080 captures from xur-255 after the owner attached arm tags,
  with no motor commands. Working tree based on `322b687`. Purpose: infer marker
  locations from the images and assess repeated detection and camera
  co-visibility. Head reads 00/01/02; hand reads 01. Privacy review: private room,
  furniture, electrical outlet and robot hardware; no people or credentials
  visible. Retain as ignored private evidence and do not publish. Reassess after
  camera aim, marker mounting, illumination or arm pose changes. Five readable
  stationary frames do not validate movement coverage or joint calibration.

- 2026-10-08: First installed marker camera assessment family under
  `.build/evidence/robotics-markers-camera/`: `head-tag00.jpg`, `hand-tag00.jpg`
  and their grayscale detector inputs. Captured stationary 1920×1080 frames
  through SSH from xur-255 after the owner installed printed tag 00 on the tray.
  Working tree based on `322b687`; no motor commands. Purpose: check actual label
  readability and onboard visibility. Native `tagStandard41h12` detection read
  ID 0 with zero bit errors in the head frame; the hand frame has no detections.
  Privacy review: robot hardware and private room details, including flooring
  and furniture; no credentials or people visible. Keep these as private ignored
  evidence, not publication assets. Reassess after camera aim, tag placement,
  lighting or robot pose changes. A successful ID read does not establish a
  calibrated camera pose, measured tag size or full joint coverage.

- 2026-10-08: Robotics marker print-kit capture family:
  `.build/evidence/robotics-marker-sheet.png` and raster/PDF proof renders under
  `.build/evidence/robotics-marker-print-kit/`. Generated from the working-tree
  `tools/Xur.Robotics/print_markers.cs`, based on `322b687`, using pinned official
  AprilTag artwork. Purpose: review complete patterns, white margins, identifiers
  and scale; rendered sheets and individual labels also undergo native AprilTag
  detection. These are digital proofs, not evidence of successful physical
  printing or camera coverage. Privacy review: tag patterns, numeric IDs and
  printing instructions only; no room images, people or credentials. Retained as
  ignored development evidence. Regenerate after artwork, dimensions or layout
  changes. Artwork retains its upstream BSD-2-Clause notice.

- 2026-10-08: Private robotics camera assessment captures in
  `.build/evidence/robotics-usb/`: `emeet-stationary.jpg`,
  `lenovo-stationary.jpg`, `emeet-settled.jpg`, `lenovo-settled.jpg` and
  `lenovo-open-shutter.jpg`.
  Live stationary frames from xur-255, captured through SSH using the host's
  FFmpeg, with no motor commands. Working tree based on `322b687`; these are
  hardware evidence, not UI or release screenshots. Purpose: identify camera
  roles, exposure and visible arm references for marker calibration. Privacy
  review: the EMEET view includes a person and private room/chassis details;
  retain all frames privately under ignored evidence paths and do not publish.
  Reassess after camera mounting, lighting, robot pose or marker placement changes.

- 2026-10-07: Reviewed private user attachments `IMG_7977.jpg`
  (`7ce58f17-58f7-4d7b-96eb-04413a87deac-18ba470e-74b2-401f-94ba-b9787d7604c0.jpg`)
  and `IMG_7976.jpg`
  (`7ce58f17-58f7-4d7b-96eb-04413a87deac-38b184af-3470-4d52-9123-ca49dae27b0e.jpg`)
  as references for installer progress layout and ordering. Capture version/date
  are unverified; reviewed on this date. Show OS download/deployment, repeated
  Anaconda output and a wrapped chunk identifier. Privacy review: no credentials,
  account names or network addresses visible. Kept private in T3 attachments;
  not copied into documentation assets or published.

- 2026-10-07: Captured the simplified server-name screen at 100×40 and 40×12
  characters and its controller keyboard at 80×25 in
  `.build/evidence/controllers/console/`. PNGs are rasterized from actual ANSI
  console frames from the working tree based on `a9bfa2b`; purpose: review field
  focus, spacing, the single typing hint and contextual Continue/Back actions.
  Synthetic names and typed text only; no live device, credentials, addresses
  or account data. Private regression evidence, not publication assets or
  physical-display captures. Regenerate when console input layout changes.

- 2026-10-07: Reviewed private, in-memory T3 collaborative browser snapshots of
  the individual-controller profile editor at 320 and 1280 CSS px, from the
  working tree based on `a9bfa2b`. The underlying synthetic Razor fixtures and
  text test receipts are under `.build/evidence/controllers/`; no snapshot PNG
  was saved or published. Purpose: inspect controller choices, disconnected
  selections, unavailable identities and mobile checkbox sizing. Privacy review:
  synthetic controller serials and fixture profiles only; preview network
  addresses may appear in private browser metadata. No live host, credentials,
  accounts or model prompts were captured. Regenerate after controller/editor
  UI changes. The published profile-editor JPEG remains due for refresh.

- 2026-10-02: Reviewed private user attachment `IMG_7968.jpg`
  (`9a815e3d-21b5-4f73-aaf3-0d5dfb2d06a1-20c5cb12-93ab-4307-b982-d01a1790ce6e.jpg`)
  for the reported post-install boot problem. Shows Anaconda/dracut waiting for
  installer media; user subsequently confirmed the SSD reached management.
  Boot source at capture is unverified. No credentials visible; kept private,
  not copied into documentation assets. Relevant to installer boot-menu changes.

Review this file before every release. Add an entry whenever a screenshot is
captured, published, replaced, or removed. Keep raw captures and browser test
output under ignored `.build/`; only reviewed, sanitized documentation images
belong in `docs/assets`. Never capture access codes, API keys, private addresses,
usernames, file paths, account names, or model prompts in public screenshots.

## Published images

| Image | Used in | Type / source | Last review | Next review |
| --- | --- | --- | --- | --- |
| `docs/assets/xur-header.png` | README header; website social sharing; synthetic workstation preview | User-supplied artwork, unchanged | 2026-09-20; no private data or embedded metadata | Branding changes |
| `docs/assets/workstations-and-llm.png` | README example profiles; legacy website asset URL | User-supplied diagram, unchanged | 2026-09-20; illustrative allocation, not a benchmark | Workstation/profile changes |

The 15 published JPEGs below were captured and reviewed on **2026-11-27 UTC**
using the Razor UI at `62bf7dc` (Nightly 26.11.015) with the website fixture
updates. The renderer uses temporary application state, simulated services and
a synthetic network inventory. The browser loads fixture responses, checked-in
app assets and the approved Xur artwork. All images were inspected visually
and checked for EXIF and location data. No live accounts, addresses, credentials,
projects, prompts, camera images or desktop sessions appear.

| Published image under `docs/assets/` | Website use | What was reviewed | Refresh after changes to |
| --- | --- | --- | --- |
| `control-panel.jpg` | Getting started | Gaming desk and Model server with Review changes on a sample host, 1200×800 | Home or profile selection |
| `workstations.jpg` | Home tour and workstation guide | Synthetic workstation identities and GPU. The desktop preview displays the Xur banner, 1200×800 | Workstations, desktop previews or Moonlight |
| `profile-editor.jpg` | Getting started | Example workstation, GPU and input assignments, 1200×800 | Profile or peripheral editor |
| `model-lab.jpg` | Home tour and models guide | Synthetic target, empty prompt and results, 1200×800 | Model lab or benchmarks |
| `update-channel.jpg` | Updates guide | Nightly selector only, with local server and key fields hidden, 944×326 | Update channel settings |
| `t3-connect.jpg`, `t3-connect-phone.jpg` | Home tour and T3 Code guide | Running fixture before pairing. No link, QR or account, 944×236 and 358×302 | T3 connection flow |
| `t3-github.jpg`, `t3-github-phone.jpg` | Home tour and T3 Code guide | Signed-out CLI. No name, account, device code or token, 944×153 and 358×175 | GitHub CLI setup in T3 |
| `network-shares.jpg`, `network-shares-phone.jpg` | Home tour and network shares guide | Read-only datasets on the reserved example host `nas.example`. Synthetic paths and IDs, 944×495 and 358×733 | SMB connection display and assignment |
| `setup-phone-sign-in.jpg` | Phone setup, console code step | Empty sign-in form and app placeholder, 390×844 | Sign-in form or mobile navigation |
| `setup-phone-account.jpg` | Phone setup, administrator step | Empty account and password fields, 390×844 | Account creation |
| `setup-phone-profile.jpg` | Phone setup, workload step | Gaming desk with a synthetic GPU and controllers, 390×844 | Profile editor or mobile navigation |
| `setup-phone-home.jpg` | Phone setup, load step | Example gaming and model profiles, 390×844 | Home or profile selection |

`eng/capture-website.cjs` stages JPEGs under `.build/evidence/website-captures/`
and fixture markup under `.build/evidence/website-fixtures/`. The images
supersede the nine desktop/phone captures reviewed on 2026-11-01 at `b766f63`.
The earlier contact sheet remains private in
`.build/evidence/release-stable/screenshots-review.jpg`.

The 2026-11-27 private site review family in `.build/evidence/website/` covers
home, download and guide renders at 1440, 768, 390 and 320 pixels as applicable,
desktop/mobile layout and asset-review sheets, and the in-thread homepage preview.
It contains public site content and the synthetic images above. The existing
private `.build/evidence/profile-editor/` and `.build/evidence/workstation-design/`
browser-test families were also exercised with the neutral example account at
the same revision. These show fixture workstation and peripheral data. Regenerate
after changes to the layout, guides, profile editor or workstation UI.

## Release review — 2026-10-04

Historical source review through `92fdea6` identified the following refresh work,
completed by the 2026-11-01 refresh. This historical comparison did not
constitute a new image capture or privacy approval; the current capture dates
and privacy outcomes are recorded in the published-image table above.

| Image | Work before the next release |
| --- | --- |
| `docs/assets/profile-editor.jpg` | Refresh: predates inline rename, conditional workstation fields, Add user placement, shared Switch profile navigation and individual controller assignment. |
| `docs/assets/workstations.jpg` | Refresh: predates desktop previews, current Settings/display controls and the removal of profile-loading and launch shortcuts. |
| `docs/assets/control-panel.jpg` | Refresh: predates Home's per-display CEC controls and Displays navigation, as well as the current picker and shared Switch profile navigation. |
| `docs/assets/model-lab.jpg` | Review and refresh if needed for shared navigation; preserve blank prompts/results and synthetic fixtures. |
| `docs/assets/update-channel.jpg` | Compare the cropped selector with current Settings; refresh if its controls or wording differ. |

For future refreshes, regenerate from synthetic fixtures, review each image and
its metadata, then record the actual source commit, date and privacy outcome
before publication.
See [release preparation](development/release-preparation.md).

## Development captures

- 2026-10-07: Captured and visually reviewed the private
  `.build/evidence/installer-progress/{download,deploy,complete,failed}-{40x20,80x25,100x40,140x50}.png`
  family and its `review.png` contact sheet. Rasterized from the actual ANSI
  console frames produced by the setup/agent fixtures, based on `a9bfa2b` plus
  the installer layout changes. Covers progress ordering, compact transfer
  counters, the divider before **Anaconda output**, repeated activity and the
  pinned diagnostics warning. Privacy review: synthetic disk identities,
  transfer counters and activity only; no live hardware, account names,
  credentials or network addresses. Private regression evidence, not published
  assets or captures of a running installation. Regenerate after installer
  progress or console layout changes.

| Capture family | Purpose | Storage / usage | Review |
| --- | --- | --- | --- |
| Website preview screenshots | Responsive homepage and guide design review | `.build/website/`; synthetic example content only, not committed | Rebuild and inspect when site layout or guides change |
| Browser regression screenshots | Desktop/mobile layouts: Home, Settings, Storage, Files, Workstations, profiles, endpoints, API keys, Model Lab | `.build/fast/`; test evidence only, not committed | Regenerated by `eng/test-fast.sh`; inspect changed pages before release |
| VM and live validation screenshots | Installation, consoles, diagnostics, streaming | `.build/evidence/`, `.build/vms/`; private evidence only | Review for secrets before any external sharing |
| User-supplied bug screenshots | Reproduce reported defects | T3 attachments; referenced in conversation, not copied into source | Keep private; add a sanitized published-image entry before reuse |

## Change log

- 2026-10-18: Regenerated private browser regression captures under
  `.build/fast/` and website checks under `.build/evidence/website/` from
  `b95b340` plus the control-panel test correction, then repeated against
  `a5a682e` plus the fix with SDK 10.0.402. The Home, Settings and
  Storage captures exercise the shared three-disk fixture at desktop/mobile
  widths. CI diagnostics from the same base are retained privately under
  `.build/evidence/main-build/ci/`. Privacy review: fixture-generated content,
  example addresses and test account names; no live host or credentials were
  accessed. These are regression evidence only, not publication assets.
  Review individual images before sharing and regenerate after affected UI
  or fixture changes.

- 2026-10-10: Reviewed transient T3 collaborative browser snapshots of the
  robot Setup emote cards at 1280 and 390 px, with layout assertions also at
  320 px. Working tree based on `3f5cb0a` plus the emote options changes.
  Purpose: review the five recording ideas, left/right selection, saved emote
  library and responsive controls. Synthetic fixtures and text evidence live
  under `.build/evidence/robot-emotes/`; snapshots remain in the private T3
  conversation and were not saved or published. Privacy review: synthetic
  robot/device identities, dataset names, calibration hashes and a dummy
  request token only; no live hardware images, personal information or
  credentials. The preview could not reach the fixture server, so actual HTML,
  CSS and scripts were loaded directly with a simulated API. Regenerate after
  emote, recording or skill review UI changes.

- 2026-10-11: Robot camera preview review family under
  `.build/evidence/robot-cameras/`, based on `3f5cb0a` plus the dynamic camera
  inventory and larger preview changes. `desktop-1920.png` is a private
  collaborative-browser capture of the actual dashboard HTML, CSS and script
  with three synthetic labeled camera frames. Browser assertions also covered
  zero, one, two, three, five and twelve cameras, refresh/reordering, isolated
  camera errors/recovery, paused observations, native image aspect ratios and
  layouts at 1920, 1440, 390 and 320 px without horizontal overflow. Local server
  navigation was unavailable, so the source document and fixture responses were
  loaded directly into the collaborative browser. Privacy review: synthetic
  camera names, device paths and generated grid images only; no live robot,
  people, room imagery, accounts or credentials. Browser metadata may contain
  the local fixture address. Keep private and regenerate after preview layout,
  inventory or capture changes. The older `.build/robot/preview/` dashboard
  captures predate these larger dynamic views and must be refreshed before reuse.

- 2026-10-07: Added Diagnostic SSH in Settings and the system report download in
  Diagnostics. Reviewed the actual Razor fixtures at 1280, 390 and 320 px in the
  collaborative browser; the new controls have no horizontal overflow. Checked
  disabled/enabled SSH states with synthetic keys and blank key inputs. The full
  private Settings fixture includes development-host network addresses and stays
  under `.build/evidence/diagnostic-access-ui/`. Local preview navigation was
  unavailable, so rendered HTML and local styles were loaded directly for layout
  checks; real HTTPS tests covered form submission and authorization. No images
  were saved or published. Older private Settings captures predate these controls;
  the published update-channel crop is unaffected.

- 2026-10-07: Reviewed private T3 attachment `image.png`
  (`d967f238-2de3-4081-933c-47809af08b92-0f7301cd-4540-47dd-adb5-91f8829ab7a2.png`)
  for the Qwen-Image-2.1 catalog-resolution error. Shows the profile editor's
  Omni model, checkpoint size, NVIDIA selection and misleading network error;
  capture version is unverified. No credentials or account details visible.
  Kept private in T3 attachments; not copied into source or published.
  Read-only live catalog checks and an unsuccessful resolve reproduced the
  error without saving the profile or starting a workload. No new screenshots
  were saved or published.

- 2026-10-06: Added the automatic update schedule and shared upcoming-window
  notice in the working tree. The private `.build/fast/updates-{desktop,mobile}.png`
  captures predate these controls and must be regenerated before release reuse.
  Checked the actual Razor fixture and local notice script at 1280, 390 and
  320 px in the collaborative browser with synthetic versions and a simulated
  update API; no overflow or live host/account data. Preview navigation could
  not reach the fixture server, so the rendered document was loaded directly.
  Screenshot capture was unavailable; no new images were saved or published.
  The published update-channel crop is unaffected by these Updates controls.

- 2026-10-05: Added desktop previews in the working tree based on `1fd77ac`.
  The generated `.build/evidence/workstation-preview/desktop.png` fixture is a
  synthetic desktop illustration for private collaborative browser checks;
  its embedded window contains example text only, with no live desktop,
  account, credentials or personal files. Browser assertions covered fresh
  capture requests, failure/retry, and layouts at 1440, 390 and 320 px using
  the actual Razor fixture. Collaborative screenshot capture was unavailable,
  so no new page screenshots were saved or published. The published workstation
  image and the older `.build/evidence/workstation-design/` capture family now
  predate desktop previews and must be regenerated before release reuse.

- 2026-10-05: Regenerated and visually reviewed the private
  `.build/fast/control-panel/{desktop,mobile}.png` family from the real Razor
  renderer, based on `cf1a88b` plus the display-power changes. Covers the new
  per-display CEC controls and Displays navigation at 1440 and 390 px widths.
  Privacy review: synthetic Example TV, Desk TV and Office monitor fixtures,
  example profiles and connector IDs only; no real host, account, credential or
  personal address appears. Test evidence only; not published. Refresh this
  family after Home or display-control changes.

- 2026-10-05: Regenerated and visually reviewed the private
  `.build/fast/updates-{desktop,mobile}.png` family from the synthetic Updates
  Razor fixture, based on `404b1b2` plus the browser-test count correction.
  The 1440 and 390 px captures show all 18 tools, including the native AMD
  gfx1103 entry, without overflow. Privacy review: fixture versions and public
  image references only; no live host, accounts, credentials or model prompts.
  These replace the retired 17-tool captures as current regression evidence.
  Regenerate after Updates UI or engine inventory changes; not published.

- 2026-10-05: Source review for the native Radeon 780M vLLM change, based on
  `c750b2a`. The private `.build/fast/updates-{desktop,mobile}.png` captures
  with 17 tools predate the new native gfx1103 engine row and are retired as
  current release evidence; regenerate this family for the 18-tool inventory
  before reuse. The published update-channel crop does not include the engine
  inventory. No new screenshots were captured or published during the live
  AMD kernel and inference tests; their text evidence remains private under
  `.build/evidence/amd-fix/`.

- 2026-10-04: Regenerated `.build/fast/updates-{desktop,mobile}.png` from the
  synthetic Updates Razor fixture, based on `a72a66e` plus the GPU-capacity and
  browser-regression fixes. Covers all 17 tools, including AMD/Intel vLLM and
  Omni, at 1440 and 390 px. Visually reviewed layout and privacy: fixture
  versions and public image references only; no live host, account, credentials
  or model prompts. Private regression evidence; regenerate after Updates UI
  or engine inventory changes.

- 2026-10-04: Regenerated `.build/website/` responsive site capture families
  (`home`, `guide` and named guide/download pages at 1440, 768, 390 and 320 px)
  from source based on `92fdea6` plus the release-documentation edits. Static
  project content and synthetic examples only; no live account, password, model
  prompt or filesystem data is injected. Privacy review: fixture/site source
  checked, captures remain private regression evidence; review images before
  external sharing. Collaborative browser snapshots of the same local website
  may contain the development server address in metadata and remain private.
  Public JPEGs were not refreshed by this pass.

- 2026-10-04: Reviewed private T3 attachment `image.png`
  (`fbc21365-4ad1-43ca-8732-030c6b0d29d8-57f564a2-6767-41b0-8f70-f38cc6216217.png`)
  for AMD/Intel vLLM support. Shows the profile editor selecting
  `fishaudio/s2-pro` with AMD GPUs and the previous NVIDIA-only validation error;
  capture version is unverified. No credentials or account details visible.
  Kept private in T3 attachments; not copied into source or published.

- 2026-10-04: Reviewed the expanded profile-editor USB section in the working
  tree based on `0c3346c`. Private T3 browser capture
  `.build/evidence/profile-editor/primary-desktop.png` shows disabled USB choices
  and retained connected/disconnected selections for a primary workstation.
  Rendered from synthetic Razor fixtures; no live devices, accounts or credentials.
  Browser checks covered 1440, 900, 390 and 320 px. Refresh this capture and the
  published profile-editor image before release when primary/device controls change.

- 2026-10-04: Captured web Wi-Fi setup at desktop and phone widths in
  `.build/evidence/network-ui/wifi-{1440,390,320}.png`. Working-tree Wi-Fi web
  controls, rendered from synthetic Razor fixtures; shows a saved open-network
  connection and a WPA3 connection error with a cleared password field. Reviewed
  for layout and privacy: example SSIDs, adapter MACs and documentation-only IP
  addresses; no live hardware, credentials or account details. Private regression
  evidence, not publication assets. Regenerate when web network controls change.

- 2026-10-04: Captured the two-stick keyboard overlay in
  `.build/evidence/console-overlay/` in the `xbox-controller` worktree, based on
  PR #22 at `32dae01` plus overlay changes. `preview-{100x40,80x25,40x20,40x12}`,
  `typed-100x40` and `password-100x40` are rasterized from actual ANSI console
  frames with synthetic `xur` text and masked password input; no live device,
  credentials, addresses or account data. Private layout and regression evidence,
  not publication assets or physical-display captures. Reviewed 2026-10-04;
  regenerate when wheel layout, feedback, masking or terminal sizing changes.

- 2026-10-04: Retired `docs/assets/speech-and-llm.png` and removed its README
  and website uses because the illustrated model-specific runtime preparation
  was removed. User-supplied allocation diagram; privacy reviewed 2026-09-20,
  with no private data. Also rechecked the published profile-editor and model-lab
  screenshots: synthetic fixture data, no references to the removed runtime.

- 2026-10-02: Regenerated the private profile-editor capture family below for
  dropdown activation and the adjacent Add user button at all four widths.
  Chromium mouse and touch checks passed using synthetic fixtures; no live
  credentials or host details were captured. Native Safari remains unverified.

- 2026-09-20: Profile editor captures in `.build/evidence/profile-editor/`
  (`existing`, `new`, and `devices` at 1440, 900, 390 and 320 px) cover the
  working-tree inline Rename control, conditional workstation name/user fields,
  field order and device assignments. Generated from synthetic Razor fixtures;
  reviewed for privacy, with no live accounts, credentials or host addresses.
  The supplied profile-title and device-permission screenshots remain private
  T3 attachments. Refresh the published `docs/assets/profile-editor.jpg` before
  the next release; it predates these editor changes.

- 2026-09-20: Refreshed private Settings captures in
  `.build/fast/control-panel/settings-{1440,390}.png` for the recovery ZIP scope,
  credential warning and HTTPS requirement. Working-tree recovery-backup feature;
  fixture UI only, no backup payloads or secrets displayed. Review the backup
  text again if included identities or restore support changes.

- 2026-09-20: Refreshed workstation overview/expanded captures and added
  `display-dialog-{1440,390,320}.png` in `.build/evidence/workstation-design/`.
  Working-tree revision adds the JSON display dialog and adjacent client refresh
  control and removes profile loading and launch shortcuts. Synthetic JSON and
  account fixtures only; private regression evidence, not publication assets.
  Published `docs/assets/workstations.jpg` should be refreshed before the next
  release because its controls predate these changes.

- 2026-09-20: Added the five reviewed synthetic app screenshots above to the dark
  website and guides. Captured responsive site previews under `.build/website/`
  and recorded automated accessibility results there. No live application or
  user-supplied screenshot was published.

- 2026-09-20: Reviewed the user-supplied Workstations screenshot in T3 attachment
  `9fbd0a96-cc1e-4308-9589-a0c4bd9ec049-f266a2e9-91c6-4c56-a84e-7c34f7aa033b.png`
  as the redesign baseline; contains account names and device details, kept private.
  Captured the working-tree redesign at 1440, 390 and 320 px in
  `.build/evidence/workstation-design/` (overview, expanded settings/pairing and
  interim previews). Synthetic fixture data and documentation-only network
  addresses; development evidence only, not published. Recheck on changes to
  workstation layout, creation, pairing or profile actions.

- 2026-09-20: Regenerated private website captures for the MIT footer/home text
  and Settings captures for source/license links. The Cloudflare setup screenshot
  was used as a private reference only and was not copied into the repository.
  Also reviewed the Cloudflare application chooser attachment
  `c3be30b2-3576-48ae-a8ef-0cf8d96e4c12-3a1fa4f9-f8a3-4200-bf82-b573dc3743d0.png`
  to locate its “Continue to Pages” link. No credentials are visible; kept in
  private T3 attachments, not published. Recheck these directions when Cloudflare
  changes its setup interface.

- 2026-09-20: Regenerated private Settings regression captures at 1440 and 390 px
  for the combined update-channel selector and contributor public-key fields.
  Synthetic update server/key fixtures. The network panel includes development
  host addresses, so these captures remain private and must be sanitized before
  publication. No credentials or live screenshots were published.

- 2026-09-20: Registered the three README artworks and existing private test
  capture families. Reviewed the supplied README images for private information.
  No live UI screenshots were added to the repository.

For each new published screenshot, record its exact file, all pages using it,
source (synthetic fixture or sanitized live capture), application version/commit,
capture date, privacy review, and the features whose next changes require a refresh.


- 2026-09-20: Files grid regression captures in `.build/evidence/files-grid/`
  (`files-1440.png` and `files-390.png`), generated from synthetic workstation
  and mount fixtures. Reviewed for privacy: only sample paths and file names;
  no credentials or real user contents. Covers AG Grid, search, paths and menus.
  Regenerate when the Files page, grid theme or action menu changes.

- 2026-09-20: Reviewed private T3 attachment
  `45ce27e6-42b7-4cb8-9b41-a4af9e7d7128-3b3cbcc3-39b5-4395-9e22-ff60d3abf7ae.png`
  as the browser error redesign baseline (HTTP 409 and excessive navigation).
  No credentials or personal data visible; kept private, not published. The
  supplied capture predates the working-tree error message and recovery changes.

- 2026-10-04: Profile-switcher capture family: private collaborative T3 browser
  snapshots and `.build/evidence/profile-switcher/switcher-*.png`, covering the
  picker, workload review and responsive menu at 1280 and 390 px. Captured from
  the profile-switcher feature branch based on `0b95f64`; no released bundle.
  Uses synthetic workstation/model/profile fixtures, including a literal HTML
  string during the escaping check. Privacy review: no credentials, personal
  files or production state; development host addresses may appear in browser
  metadata, so keep these captures private. Regenerate after changes to the
  dialog, shortcuts or navigation. Review existing public UI screenshots for
  the new Switch profile navigation entry before the next release.
  Follow-up on 2026-10-04, based on `a72a66e`: the previous picker captures
  predate Unload all and the login-free desktop picker. Regenerate this family
  and the Settings/console images before release to include Profile access
  and the console Switch profile entry. Collaborative browser assertions used
  synthetic fixtures at 1280 and 390 px; screenshot capture was unavailable
  during this follow-up, so no replacement images were published.

- 2026-10-05: Desktop switcher hover capture family:
  `.build/evidence/overlay-dpad/hover-buttons.png` and `hover-profiles.png`.
  Private Qt Fusion renders from the Fedora builder, using the production
  stylesheet in `t3code/fix-overlay-dpad`, based on `1fd77ac`. The button grid
  compares normal, hovered, pressed and disabled states; profile rows compare
  hovered and selected text. Purpose: check contrast after the desktop switcher
  navigation and hover changes. Privacy review: synthetic control/profile names
  only, with no credentials, personal files or production state. These are
  focused style probes, not captures of a running workstation. Regenerate after
  changes to desktop control colors or states; review full desktop picker and
  review-screen captures before release.

- 2026-10-10: Stationary head camera capture-mode comparison family:
  `.build/evidence/robot-camera-controls-20261010/head-640x480.png` and
  `head-1920x1080.png`, captured around 16:55 UTC on xur-255 running Xur
  26.10.032 with the robotics container from commit `bd2f18c`.
  Purpose: compare actual arm coverage across advertised RGB capture modes
  before motorized re-aiming or segmentation work. No motor commands were sent;
  image controls were unchanged, and capture mode was negotiated for each image.
  Privacy review: visible robot arms, tags, tray, exposed camera board and nearby
  room surfaces; no people, credentials, screens or readable personal documents.
  Keep these live room images private and exclude them from source archives.
  Regenerate after camera mounting, head pose, capture mode or arm pose changes.

- 2026-10-08: SO-101 tag-mount prototype v1 CAD capture family:
  `.build/evidence/so101-tag-mount/upstream-links.png`,
  `upstream-sections.png`, `clip-review.png`, and `clip-on-link.png`.
  Private geometry inspection and prototype review renders from
  `tools/Xur.Robotics/cad/so101_tag_clip.py` and TheRobotStudio/SO-ARM100
  commit `a758567c3978dfeefe282ede0500085a48fe8f78`; no released application
  version. Shows the measured upper-arm rail, print orientation and proposed
  collar placement. Upstream-link images retain their Apache-2.0 provenance;
  original Xur mount geometry is MIT. Privacy review: synthetic CAD geometry
  only, no credentials, people, user files or live robot camera imagery.
  Regenerate if the source arm, clip dimensions, placement or label size
  changes. These renders do not establish physical fit or motion clearance.

- 2026-10-29: Regenerated the private `.build/fast/updates-{desktop,mobile}.png`
  capture family from the synthetic Updates Razor fixture at `9933c8d` plus the
  audio.cpp inventory test correction. Covers 21 tools at 1440 and 390 px; the
  browser checks pass without horizontal overflow. Fixture-data privacy review:
  synthetic versions and public image references only, with no live host,
  account, credentials or model prompts. These supersede the 18-tool captures
  for regression evidence. Not published; regenerate after inventory/UI changes.

- 2026-12-29 — Private browser regression captures from `dbfb3d2` with the
  local QEngine changes. These cover profile editing at four widths in
  `.build/evidence/profile-editor/{devices,existing,new}-{1440,900,390,320}.png`,
  endpoint listings in `.build/fast/control-panel/endpoints-{desktop,mobile}.png`,
  chat and benchmarks in `.build/fast/model-lab/{desktop,mobile}-{benchmark,chat}.png`
  and the 22-tool inventory in `.build/fast/updates-{desktop,mobile}.png`.
  The inventory supersedes the 21-tool captures. Privacy review found synthetic
  fixtures and public image references only, without live accounts, credentials
  or private prompts. Regenerate after changes to these pages.

- 2026-12-30 — Regenerated the private profile editor regression captures in
  `.build/evidence/profile-editor/{devices,existing,new}-{1440,900,390,320}.png`
  at `dbfb3d2` with the QEngine catalog changes to check GPU selection and
  editing at each width. The fixtures use synthetic devices and users. Privacy
  review found no live host details, secrets or private model data.

- 2027-01-01 — Private Model lab regression captures from `4a8dfad` with the
  local Video tab changes. `.build/evidence/video-lab/{desktop,mobile,compact}.png`
  covers the H3 form, keyframe upload, player and history at 1440, 390 and
  320 pixels. `.build/evidence/model-lab/{desktop,mobile}-{benchmark,chat}.png`
  covers the other tabs and supersedes the corresponding captures in
  `.build/fast/model-lab/`. Privacy review found synthetic workloads, test
  prompts, a local test pattern and an Xur icon only. No private uploads,
  credentials or live host information. Regenerate when Model lab changes.
