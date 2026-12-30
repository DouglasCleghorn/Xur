# Model lab

Included in application update 2026.09.18.3.

Open **Models → Benchmark & test chat** or **Model lab** in navigation. Load a
llama.cpp, vLLM or [QEngine](model-catalog.md#qengine-on-nvidia-gpus)
text-chat workload first. Only running, published endpoints
are offered; arbitrary URLs and unloaded downloads are not test targets.

## Benchmarks

Choose a prompt, request count (1–64), concurrency (1–8), output token limit
(1–4,096), temperature, and optional warm-up. One benchmark runs at a time;
individual requests have a three-minute limit and the run has a fifteen-minute
limit. The warm-up response is retained but excluded from summary metrics.

Each finished run, including cancelled and failed runs, saves a permanent
`/var/lib/xur/benchmarks/<id>.json.gz` result with owner-only permissions. This
losslessly compressed JSON file contains the full results and sampled telemetry,
independent of VictoriaMetrics availability or its 12-month retention. It is
written atomically once and is not automatically deleted. The adjacent `.json`
file is a metadata/recovery index, not the complete result.

Results survive page navigation, profile changes and reboots. On startup,
unfinished runs become Interrupted; available partial data is recovered and
archived, with missing samples reported. The page lists the latest 100 runs;
older artifacts remain on disk. Export JSON reads the permanent result and
returns ordinary JSON with the original settings and all recorded context:

- Model recipe, pinned repository revision or model files, the recipe's engine
  image reference, launch arguments, workload fingerprint and instance identity.
- Profile, Xur bundle, GPU hardware, and other workloads at the start and end.
- GPU VRAM, utilization, power, driver version and process readings approximately
  every two seconds, with simultaneous workload snapshots.
- Individual timing, server input/output token counts, finish reason, response,
  reasoning output, and request failures.

The recorded engine image comes from the saved recipe. With rolling engine
channels, it does not identify the actual image digest resolved at startup.
Record the running container's image identity separately when comparing engine
versions; the benchmark export alone does not establish that identity.

Time to first token is measured at the first nonempty content/reasoning chunk,
not at a role-only event. Output throughput is server-reported completion tokens
divided by the request wall-time interval, including concurrent overlap. It is
not decode-only speed or a quality evaluation. Missing token counts are unknown;
chunks are never treated as tokens. Summary throughput is unavailable if measured
requests fail. Peak VRAM is a **sampled** peak and can miss short spikes.

The same prompt is reused. Prompt caching, warm-up, concurrent users, other
workloads and measurement overhead affect results. Compare runs with matching
settings and context. A route/instance change stops or rejects subsequent
requests instead of silently following a different model.

A benchmark keeps the application's update guard active until it finishes.
Cancel run stops in-flight requests and saves completed ones. Reboots can still
interrupt a run. Container environment variables are not copied into snapshots.

## Test chat

The native Razor/JavaScript page supports multi-turn messages, streaming text,
separate reasoning, a system prompt, output limit, temperature, stop, clear,
and copy. It uses the existing authenticated HTTPS app and private inference
gateway, with no additional public listener or external service. Output is
rendered as text; model-provided HTML is never executed. Conversations remain
only in the current tab. An interrupted answer is not added to subsequent context.

For a richer React chat UI, assistant-ui is an option:
https://www.assistant-ui.com/docs . The current basic tester keeps Xur's existing
frontend and has no new browser dependency or CDN requirement.

## Validation

`bash eng/test-fast.sh` includes streamed fixture-engine tests, real HTTP model
lab API tests, gateway route-pinning tests and desktop/mobile Playwright checks.
Fixtures verify cancellation, restart recovery, partial/error results, unknown
usage, context retention, output escaping and responsive controls. These are
functional checks. A separate [September 20 live retest](../releases/live-model-retest-2026-09-20.md)
records Qwen measurements with their limits; the automated
fixtures are not physical-GPU benchmark evidence.
