# GPU monitoring

GPUs appears in the desktop navigation and More on phones. Every detected
PCI/DRM display or compute adapter is listed by stable identity, including Hyper-V
VMBus displays. Assigned workload names and states come from the observed runtime,
not from a saved profile that has not been loaded.

Current utilization, VRAM, power, and temperature are prominent. VRAM and power
history are always visible. Details contains driver/device information, fans,
clocks, performance state, process observations, and utilization/temperature
history. The shared selector offers 15 minutes, one hour, and 24 hours. Pointer
inspection shows each sampled value and timestamp. Missing samples break the line.

The agent samples about every 15 seconds, even with no browser open, and stores
full-resolution history in local VictoriaMetrics with 12-month retention. The
30-minute disk flush interval reduces SSD writes; abrupt power loss can lose recent
buffered samples. Clean shutdown saves them. Existing JSON history is imported
and retained for recovery; see [telemetry storage](../development/telemetry.md).
API time ranges filter the history sent to the browser. Browser polling pauses
when its tab is hidden; collection continues. Identity uses
PCI or VMBus/sysfs paths, never a transient GPU index. A changed device list causes
a page refresh; reading/assignment changes update in place.

Pages share the latest sample. The agent refreshes hardware inventory about once
a minute and can serve the previous inventory for up to two minutes during a
refresh. It checks topology every five minutes, sooner if a card changes or
the last check failed. Benchmarks take fresh sensor readings. Workload planning,
assignment and release checks query the current hardware.

For NVIDIA, the agent opens the driver's [NVML library](https://docs.nvidia.com/deploy/nvml-api/latest/nvml-api-reference.html)
on demand and reuses handles by PCI address. It checks the UUID before reading
an identified card and discards handles on device loss. If native readings fail,
one `nvidia-smi --query --xml-format` call covers all affected cards in a sample.
Detailed NVLink checks and diagnostic probes still use `nvidia-smi`.
AMD, Intel and other DRM devices expose available values through sysfs/hwmon. Values
that the driver does not report remain null/Not reported, including virtual
adapters with no dedicated-memory or power sensor. NVIDIA process memory comes
from vendor output; DRM process ownership also inspects real open device nodes.
Only process names from `/proc/<pid>/comm` are displayed, never command arguments.

`GET /api/gpus?minutes=15|60|1440` is authenticated. Installer mode disables it.

Tests use a simulated NVML library to check handle reuse, memory layouts, fresh
sensor readings, process lists and fallback. Other fixtures cover NVIDIA XML
variants, sensor unit conversion and missing values. Installed VM tests cover actual DRM
inventory, workstation assignment, history sampling, authentication, and responsive
layouts. Four-card chart screenshots are explicitly browser-only layout fixtures;
they are not physical GPU measurement evidence.

Reference: [NVIDIA System Management Interface](https://docs.nvidia.com/deploy/nvidia-smi/).

## Persistent display labels

Short labels such as **GPU 1** come from the persistent registry in
`/var/lib/xur/gpu-labels.json`. For NVIDIA cards a hardware UUID lets the label
follow a PCI-slot move; adapters without a hardware UUID use their bus identity.
Removed cards do not renumber the others. These labels aid recognition; profile
allocations still use PCI identities, so review assignments after moving hardware.
