# Model lab

Open **Model lab** in navigation or from **Models**. Choose **Benchmarks** or
**Test chat** for a running llama.cpp, vLLM or [QEngine](model-catalog.md#qengine-on-nvidia-gpus)
text model. Choose **Video** for MiniMax H3. Each tool offers the running
workloads that have a published endpoint and support that task.

## Video

Load a [MiniMax H3 profile](model-catalog.md#minimax-h3-video-with-audio).
Select **Generate video** on the running workload to open **Model lab → Video**
with that workload selected. The page uses your Xur sign-in and the existing
vLLM-Omni service. If you load a profile in another tab, select **Refresh**.

1. Describe the scene, movement and sound. **Guided prompt** formats a
   single shot using [MiniMax's prompt sections](https://github.com/MiniMax-AI/MiniMax-H3/tree/main/skills/h3-prompt-writing).
   Enter the soundscape and background music separately. Use **None** for
   either field if appropriate. A plain prompt goes to the model as written.
2. With **FL2VA** or **FL2VA from disk**, leave the frames empty for text
   generation or add a first frame, a last frame, or both. Guided prompts
   align the keyframes to the beginning and end of the selected duration.
   With **Ref2VA**, attach at least one image or video. You can mix up to
   nine images, three videos and three audio files, with twelve files in
   total. Use the numbered labels beside each file to identify it in your
   prompt. Changing between FL2VA and Ref2VA requires loading the matching
   workload in Profiles.
3. Start with 672 × 384, 5 seconds and 50 steps on four RTX 3090s. The
   controls allow 4–15 seconds and 1–100 steps. Larger frames and longer
   clips can require more memory. Leave **Seed** blank for a different
   random seed on each submission, or choose a value to repeat it.
4. Select **Generate video**. Keep the profile loaded while Xur renders.
   You can close the tab and return later. The queue holds up to eight
   jobs including the active one and runs one at a time across Model lab.
   **Cancel** removes a waiting job or requests cancellation from Omni.
   An active model step may take time to stop.

The lab accepts JPEG, PNG and WebP images, MP4, WebM and MOV videos, and
MP3, WAV and FLAC audio, up to 24 MiB combined per submission. Model-specific
media limits still apply. Each render has a six-hour timeout and a 512 MiB
output limit. If the workload changes before a queued job starts, Xur stops
that job. Restarting Xur interrupts unfinished jobs.

Select a result in **Video history** to play or download its MP4, inspect
its settings, or delete it. **Reuse settings** fills in the prompt, settings
and actual seed. Reattach any input files before submitting again. Xur keeps
the uploads only while processing the job. Finished videos and job records
including prompts remain in the server's private `/var/lib/xur/videos/`
directory across profile changes and restarts until you delete them.
Anyone with access to the Xur manager can view these results.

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
usage, context retention, output escaping and responsive controls. The video
tests send multipart requests to a simulated Omni endpoint and exercise
playback with a synthetic MP4. These are
functional checks. A separate [September 20 live retest](../releases/live-model-retest-2026-09-20.md)
records Qwen measurements with their limits; the automated
fixtures are not physical-GPU benchmark evidence.
