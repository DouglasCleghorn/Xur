# Models and gaming workstation

Create a profile and choose **Workstation**, **llama.cpp**, **vLLM**,
**vLLM-Omni**, **QEngine**, or **Container** under **Workload type**. Names, workload IDs and
routes are generated automatically. The model selector searches Unsloth’s GGUF
models for llama.cpp, Hugging Face text-generation models for vLLM, and the
upstream lists for vLLM-Omni and QEngine. The QEngine picker shows the full
catalog. Other searches return up to 100 matches, ordered by upstream downloads
where available. Typing narrows the search.

GGUF choices include the published quantizations. Q4_K_M is preferred when
available. Xur imports numeric sampling defaults from Unsloth’s default YAML,
matching family, and matching model YAML, and records the exact settings commit.
Xur starts new GGUF selections with one concurrent slot and leaves the context
size unset. [llama.cpp](https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md)
reads the model's context length and can reduce it to fit available GPU memory.
For llama.cpp, use **Add GPU** and **Remove** beside each GPU selector. A newly
selected model starts in CPU mode; adding GPUs selects the matching CUDA, ROCm
or Vulkan engine. Select up to 16 GPUs from the same vendor. Removing every GPU
returns to CPU mode. Existing profiles retain their saved GPU count and order.
Changed multi-GPU allocations use llama.cpp's layer split with equal tensor
proportions. Xur checks the estimated per-GPU memory before saving.
For vLLM and vLLM-Omni, GPU count is estimated from checkpoint size, observed
capacity and a memory allowance. The editor selects unoccupied compatible GPUs
and permits choosing different devices. Each GPU belongs to one workload per profile.
Actual peak memory can exceed the estimate; startup failures remain visible.

For vLLM checkpoints with Qwen4 n-gram embeddings, **N-gram table** defaults to
**System RAM**. On NVIDIA CUDA and Intel XPU, **Read from model files (SSD
recommended)** reads table rows on demand from the selected library. Local SSDs reduce latency on
uncached reads. Both placements use the same checkpoint. Xur reads the Safetensors
headers at the selected revision to show the table size and deduct its bytes from
the GPU weight estimate. **Model format** shows the full weight download. On an
older saved recipe, **Apply n-gram placement** recalculates the GPU allocation.
Save the profile and reload it to use the new settings.
See the [vLLM Engram guide](https://docs.vllm.ai/en/latest/features/engram/).

Selecting a model resolves its repository commit, file hashes and engine channel.
All shards of a split GGUF are downloaded and verified before launch. Cached
weights live under `/var/lib/xur`; immutable selected recipes are stored in
`/var/lib/xur/catalog-selected`. Refreshing search never modifies an existing
profile or a running model. GGUF sampling provenance does not restart a model
when the actual runtime arguments and files are unchanged.

llama.cpp has current upstream CPU, CUDA, ROCm and Vulkan image channels. vLLM and
vLLM-Omni support NVIDIA CUDA, AMD ROCm and Intel XPU. For these two engines, choose **AMD GPUs** or
**Intel GPUs** under **Run on**, or use **Automatic** to select an available
GPU vendor. GPU engines require healthy devices with observed dedicated memory;
Intel capacity comes from the i915/xe kernel memory-region query. Integrated
GPUs without dedicated memory are not assigned capacity from system RAM.
They invoke their upstream `vllm serve`
commands with the selected checkpoint revision; Omni uses `--omni`. vLLM uses
tensor parallelism across the allocated GPUs. Omni uses its upstream deployment
defaults unless a model has a dedicated recipe such as MiniMax H3. Models requiring
custom deployment files or publisher patches need dedicated recipes. The model
list is discovery, not a guarantee that every upstream architecture runs in the
current engine. Save an authorized Hugging Face token in **Settings** for gated
repositories and obtain any required publisher access first. Xur's catalog and
model downloaders use the saved credentials; a token does not grant access the
account does not already have. Review the linked model license before applying.
Model weights are not bundled.

vLLM accepts Transformers `config.json` checkpoints with Safetensors or
PyTorch `.bin` weights. Native Mistral checkpoints use `params.json`, their
consolidated Safetensors weights and the Mistral config/tokenizer/weight loader.
The catalog selects native Mistral weights when available, otherwise preferring
Safetensors over PyTorch. Xur passes [`--max-model-len auto`](https://docs.vllm.ai/en/stable/configuration/engine_args/#-max-model-len)
to vLLM for text models. At startup, vLLM uses the checkpoint's context length
if it fits and reduces it when GPU cache capacity is smaller.
Alternate serializations and training-state files are
excluded from the capacity estimate. Search includes PyTorch-only repositories.
vLLM-Omni also accepts
Diffusers pipelines, such as Qwen-Image-2.1, that publish `model_index.json`
and component configurations instead. Xur checks these files at the selected
checkpoint revision during selection and startup. Published Safetensors,
PyTorch and consolidated Mistral shard indexes select and validate the complete
weight set; missing shards or invalid paths fail before recipe creation.
Quantization in `hf_quant_config.json` and packed embedding names in shard
indexes receive the same compatibility checks as inline configuration.
Missing configuration and
upstream HTTP errors are reported separately from connection failures; denied
access points to repository permissions and the Hugging Face token in Settings.

### Cohere Transcribe 2 on vLLM

Select **vLLM** and search for `CohereLabs/cohere-transcribe-2.0-vllm` or
`CohereLabs/cohere-transcribe-2.0-nano-vllm`. Xur recognizes the Cohere ASR v2
architecture in the checkpoint and leaves `--max-model-len` unset. vLLM reads
the decoder limit from the checkpoint's generation settings. The
[2B](https://huggingface.co/CohereLabs/cohere-transcribe-2.0-vllm/blob/main/generation_config.json)
and [Nano](https://huggingface.co/CohereLabs/cohere-transcribe-2.0-nano-vllm/blob/main/generation_config.json)
checkpoints currently specify 512 decoder tokens in `generation_config.json`
under `max_length`.

## MiniMax H3 video with audio

Choose **vLLM-Omni** and search for **MiniMax H3** or paste
[`MiniMaxAI/MiniMax-H3`](https://huggingface.co/MiniMaxAI/MiniMax-H3).
Select a **Video task** before saving the profile.

| Selection | Request task | Input |
| --- | --- | --- |
| FL2VA | `t2va` or `fl2va` | Text alone, or text with a first and/or last keyframe |
| FL2VA from disk | `t2va` or `fl2va` | Same inputs, with weights read on demand on one NVIDIA GPU |
| Ref2VA | `ref2va` | Images or video, optionally with audio |

Each task directory is about **135 GiB**. Both FL2VA modes reuse the same
files. Xur downloads only the selected directory at the saved revision and
checks its components, shard indexes and file sizes. Before startup it verifies
the cached Python files against that revision's Git or LFS hashes. Switching to Ref2VA
requires saving and reloading the profile. Review the
[MiniMax license](https://huggingface.co/MiniMaxAI/MiniMax-H3/blob/main/LICENSE)
and the linked revision before loading. H3 requires `--trust-remote-code` to
run MiniMax's video and audio codecs. Only the download container receives
the optional Hugging Face token. The server mounts the repository read-only.

### Choosing hardware

- **FL2VA from disk** uses [file-backed offload](https://github.com/vllm-project/vllm-omni/pull/10512).
  Xur allows one 16 GiB or larger NVIDIA GPU. Use a local SSD, small frames and
  `quality=lossless`. Reading weights repeatedly can make generation slow.
- **FL2VA and Ref2VA** support one, two or four NVIDIA GPUs with at least
  24 GiB each. If the checkpoint needs offload, **Automatic** chooses four
  eligible cards when available, then two, then one. To reserve a pair for
  other workloads, choose **2 NVIDIA GPUs** under **Run on**. With one card,
  layer offload needs room in system RAM for the checkpoint and transfer buffers.
- If the entire checkpoint fits with headroom, Xur uses one NVIDIA or AMD
  GPU without offload in automatic mode. Upstream's AMD targets are Instinct
  gfx942 and gfx950. CPU and Intel execution are unavailable for H3 video.

### Four RTX 3090s

Choose **4 NVIDIA GPUs** under **Run on**, then select four dedicated cards
in the desired order. Xur preserves the order and count when reopening the
profile. If a card becomes unavailable, an explicit four-GPU selection fails.

Xur uses the [upstream four-card 24 GiB recipe](https://github.com/vllm-project/vllm-omni/blob/main/recipes/MiniMaxAI/MiniMax-H3-4090.md).
Two tensor-parallel pairs split the sequence of a single video (TP2 × USP2).
All four GPUs share text encoding and tiled video decoding. During denoising,
each pair keeps the first 12 of 50 transformer blocks in VRAM and streams
the other 38 from pinned system RAM over PCIe at each step. Two 24 GiB cards
also keep 12 blocks. The [two-card 32 GiB recipe](https://github.com/vllm-project/vllm-omni/blob/main/recipes/MiniMaxAI/MiniMax-H3-5090.md)
keeps 20.

Both multi-GPU modes check for **200 GiB available system RAM** before
downloading. Upstream recommends 384 GiB installed. Start with one request
at a time. The four-card recipe was measured on RTX 4090s. Performance and
peak memory on RTX 3090s remain unverified.

### Request a video

After loading, choose **Generate video** under **Profiles → Running workloads**
or open [Model lab → Video](model-lab.md#video). The lab supports queued
renders, keyframe and reference uploads, playback and saved settings.

For an API client, find the route in **Profiles → Running workloads → Details**.
Set `XUR_URL` to the server origin, `ROUTE` to the workload route and
`XUR_TEST_KEY` to a [Testing API key](api-keys.md). With either FL2VA mode,
this sample waits for a short MP4 with synchronized sound.

```sh
curl --fail --show-error --silent "$XUR_URL/inference/$ROUTE/v1/videos/sync" \
  -H "Authorization: Bearer $XUR_TEST_KEY" \
  -F 'prompt=Small waves wash over smooth pebbles on a quiet beach at dawn.' \
  -F 'width=672' -F 'height=384' -F 'aspect_ratio=16:9' -F 'fps=24' \
  -F 'quality=lossless' -F 'num_inference_steps=50' -F 'flow_shift=12' \
  -F 'extra_params={"task":"t2va","duration":5,"audio_flow_shift":3}' \
  --output beach.mp4
```

For longer jobs, submit the same form to `POST /inference/$ROUTE/v1/videos`,
poll `GET /inference/$ROUTE/v1/videos/{id}` and download the completed MP4
from `GET /inference/$ROUTE/v1/videos/{id}/content`. See the
[Omni video API](https://docs.vllm.ai/projects/vllm-omni/en/latest/serving/videos_api/)
for reference uploads. The LLM endpoints page lists only language models.

## QEngine on NVIDIA GPUs

Choose **QEngine · NVIDIA GPUs** in the profile editor. Search for a model
such as `Qwen4` or paste a Hugging Face repository link. Xur reads
[QEngine's setup catalog](https://github.com/bpx03/QEngine/blob/main/tools/setup/models.json)
and automatically lists new model families and alternate versions published
there. A new family using the existing catalog format and container interface
needs no Xur update. You can search by the publisher's model name or repository.

Xur fetches the list when you first browse QEngine models and caches it for
one hour. Once that hour has passed, the next search or model selection checks
for changes. There is no background polling. If the connection fails, Xur
can still use its last downloaded list. Browsing only downloads metadata.

**Model format** shows the download size. Xur uses the catalog's recommended
revision when present and otherwise resolves the repository's current commit.
The saved selection retains that revision, its file filters, model directory
and GPU settings across catalog changes.

Check the [hardware guide](https://github.com/bpx03/QEngine/blob/main/docs/hardware.md)
before loading. The host needs a CUDA 13.1-capable NVIDIA driver. Xur checks
the GPU count and per-card memory for the selected model. GPU architecture,
peer access, free VRAM, system RAM and disk space also affect whether it runs.
Some models use substantial host memory or read weights from disk. Use
**Add GPU** and **Remove** to adjust the allocation. The order of the selectors
determines device order. For new families, the editor uses the GPU counts and
memory requirements in the catalog. If a variant has no suggested setups,
Xur starts with one NVIDIA GPU and lets you assign more. QEngine checks the
actual fit at startup. Leave **Serving context (tokens)** blank for QEngine's
default or enter a limit to pass as `--max-ctx`.

Save and load the profile. Xur pulls `ghcr.io/bpx03/qengine:latest` and uses
the image's Hugging Face client to populate the shared model cache. Only the
download container receives the optional Hugging Face token from Settings.
The server has read-only access to the selected repository and any shared
Hugging Face files the checkpoint uses. Xur mounts those files individually
and keeps tuning data in a persistent workload volume. Following the
[container guide](https://github.com/bpx03/QEngine/blob/main/docs/docker.md),
the server shares host IPC, allows unlimited locked memory and disables
SELinux container labeling. Xur publishes the API through its gateway after
the health check succeeds. The separate metrics port stays unpublished.

Use **LLM endpoints**, **Model lab** or **OpenCode · Xur** in T3 to connect.
The served model ID is `model`. This integration uses the text image and base
checkpoints. It skips the optional Muse Glimmer assistant and Inkling accelerator
downloads. Model licenses and access restrictions still apply.

## Engine updates and recovery

`catalog/engines/Containerfile` selects the upstream rolling channels: `server`
and its GPU variants for llama.cpp, and `latest` for vLLM's CUDA, ROCm and XPU
images and vLLM-Omni's CUDA image. Omni ROCm uses the published `v0.28.0` image
because upstream does not publish a ROCm `latest` tag. Intel Omni is built on
the host from the mirrored vLLM XPU `v0.30.0` base and the matching pinned Omni
source using `catalog/engines/omni-xpu.Containerfile`; upstream has no prebuilt
Omni XPU image. The first Intel Omni start needs network access and disk space
for the base image and build layers. Later starts reuse those layers. These
two pinned Omni variants are updated through changes to their manifests.
Radeon 780M (`gfx1103`) text vLLM uses a separate native image built on the
host from `catalog/engines/vllm-rocm-gfx1103.Containerfile`. Xur matches the
selected PCI address to the kernel's KFD compute target. The pinned AMD
TheRock SDK and PyTorch device packages provide native kernels, and vLLM
`v0.31.0` is compiled for the same target. The first build needs network
access and additional disk space; later starts reuse build layers. All GPUs
selected for this variant must use `gfx1103`. GPU memory checks still apply.
Xur starts this variant with `--enforce-eager`: the compiled warm-up caused
GPU hangs on the physical Radeon 780M, while eager inference passed. This
disables graph compilation and capture, so do not assume a throughput benefit
over llama.cpp. When running the native image directly, include this flag.
This native variant has its own entry on Updates and its own compatible
cached-image fallback. A failed build cannot reuse a stock ROCm image that
lacks the target. Omni continues to use its separate upstream image.
Before each model-container start, Xur refreshes the chosen image or builds the
Intel Omni layer. This includes restarting a stopped container or loading an
older saved selection. If the
image changed, Xur recreates the stopped container and keeps its model-cache
volume. Running engines continue using their current image until their next
start. If the pull fails, Xur uses the newest downloaded image for the same
engine and device variant. If no tagged base remains locally, it can reuse the
image retained by the stopped container. Model-specific Fish runtime preparation
was removed; the generic Omni channel does not supply that former integration.
Intel Omni build failures use the same compatible-image fallback; a failed first
build without a cached image fails clearly. Docker Hub images always use
`mirror.gcr.io`, with no Docker Hub fallback. GHCR images use their upstream registry.
The workload logs record the failed pull and cached image identity. Startup
fails only if no usable image is available locally.
Model weights and launch settings remain the selected versions.

The Updates page identifies these engines as updating at container start.
Models from the loaded profile restart automatically after an exit or reboot.
Every automatic start follows the same update check and cached-image fallback.
Once the model is healthy, Xur publishes its current local port to the gateway.
Recovery leaves healthy peers running and retries failed starts after one minute.
An intentional unload keeps models stopped; saving a profile does not start it.
Load selects a profile, and Resume retries a failed manual profile change.
User-prepared containers keep their selected image and existing restart behavior.

The supported Qwen MTP recipe uses `--max-num-seqs 1`, aligned Mamba cache,
disabled prefix caching and three MTP speculative tokens. Loading or resuming a
legacy saved Qwen MTP recipe repairs the known missing settings automatically;
there is no need to reselect that model solely for this migration. This repairs the saved launch settings independently of the engine image update.

Qwen MTP passed the [September 20 live smoke tests](../releases/live-model-retest-2026-09-20.md).
Those tests do not establish Qwen3-ASR, every catalog model, or every GPU as
working.

## Gaming workstations

Gaming workstation starts the installed Bazzite Plasma desktop in its own PAM
session, Unix user and logind seat. KWin uses the selected DRM card. Persistent
users retain their home and Steam data; temporary users have separate disposable
homes. Successful workstations return after reboot.

Profiles support simultaneous workstations on distinct GPUs and users. USB
selection supports devices and hubs; display audio follows the GPU, USB audio
follows its assignment, and built-in audio belongs to the primary workstation.
See [multiple workstations](../architecture/multiple-workstations.md) for exact
matching behavior and outstanding physical acceptance tests. Separate desktops
on outputs of a single GPU remain unsupported.

## Authenticated catalog APIs

- `GET /api/catalog/search?q=Qwen&engine=llama.cpp`
- `GET /api/catalog/search?q=Qwen4&engine=QEngine`
- `GET /api/catalog/options?model=unsloth/SmolLM2-135M-Instruct-GGUF&engine=llama.cpp`
- `POST /api/catalog/resolve` with `model`, `revision`, `variant`, `engine`, and
  `device` (`Auto`, `CPU`, `NVIDIA`, `AMD`, or `Intel`).

Resolve returns the registered immutable recipe to use in a profile. Browser
requests require the same session and antiforgery protection as other mutations.
API clients should use an **Automation** API key for catalog resolution; see
[API keys](api-keys.md). The one-time setup code is not a lasting API credential.

Sources: [Unsloth inference defaults](https://github.com/unslothai/unsloth/tree/main/studio/backend/assets/configs),
[Hugging Face Hub API](https://huggingface.co/docs/hub/api),
[vLLM-Omni supported models](https://github.com/vllm-project/vllm-omni/blob/main/docs/models/supported_models.md).

GPU installation references: [vLLM CUDA/ROCm/XPU](https://docs.vllm.ai/en/latest/getting_started/installation/gpu/),
[Omni ROCm](https://github.com/vllm-project/vllm-omni/blob/main/docs/getting_started/installation/gpu/rocm.inc.md),
and [Omni XPU build](https://github.com/vllm-project/vllm-omni/blob/v0.30.0/docker/Dockerfile.xpu).
GPU backend support does not establish compatibility for every model or GPU
architecture. AMD and Intel serving still need acceptance tests on physical
hardware, including the Fish checkpoint shown in the reported configuration.

## Packed token embeddings

The current generic vLLM recipe does not support checkpoints with packed token
embeddings. Metadata validation rejects them before creating a recipe or launching
a saved workload. The reported `embed_tokens.weight_packed` loader error is a
runtime/checkpoint mismatch, not a slow download. Terminal initialization errors
are surfaced from engine logs during readiness checks; model containers only gain
automatic restart after passing health checks.

`lued/Qwen3.8-27B-INT8-W8A16-DFlash2` at revision
`2971c64ba386dd3faa6884cc215f67b3b2477a3e` requires its author's patched vLLM runtime
and a separate drafter. That custom runtime is not implemented here. It is not the
owner's MTP recipe, and Xur does not substitute between the two.
See the [pinned model instructions](https://huggingface.co/lued/Qwen3.8-27B-INT8-W8A16-DFlash2/blob/2971c64ba386dd3faa6884cc215f67b3b2477a3e/README.md).

For speech, transcription and music workloads, see [audio.cpp](audio-cpp.md). Its
profile presets open the upstream audio model manager rather than the text-model
Hugging Face picker.
