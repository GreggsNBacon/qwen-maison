# Big models (AirLLM) and auto-update — design

Date: 2026-12-12 · Status: draft, ready for owner approval

## Why

maison picks models that fit the user's GPU. Bigger models (70B and up, up to Qwen3-235B) don't fit, so users can't try
them. [AirLLM](https://github.com/lyogavin/airllm) runs such models on small GPUs by loading one layer at a time from
disk. It is slow (seconds per token), but it makes big models possible for chat, with no new hardware.

Separately, maison only *tells* the user a new version exists (title-bar button, opens the release page). Users want
updates to install themselves.

## Goals

- A switch in Settings, off by default, that installs AirLLM. Once it's on, Chat can use big models with no further setup.
- Big models appear in the chat model picker, labelled as big and slow. Picking one routes that chat to AirLLM;
  every other chat stays on Ollama.
- The AirLLM component updates itself when GitHub or PyPI has a newer release (opt-in toggle), and can be rolled back.
- maison updates itself from GitHub releases: download, verify, swap on restart, roll back on failure (opt-in toggle).

## Non-goals

- Claude Code and Qwen Code on AirLLM. They need tool calling and fast tokens; AirLLM has neither. The UI says so.
- The AI pool using AirLLM models (later).
- Running AirLLM on a remote AI PC (later).
- Reusing Ollama's GGUF files. AirLLM needs original HF weights, a separate download.

## Anti-goals

- Making the default setup longer or harder. Nothing Python-related is installed unless the user turns the switch on
  (this keeps the Chat spec's anti-goal "no Python/Docker for friends" intact).
- Any download or update the user didn't opt into, or one that fails halfway and leaves maison unusable.
- Touching the user's own Python, PATH or `~/.claude`/`~/.qwen` settings.

## Design

### 1. Sidecar

AirLLM is a Python library, so it runs in a child process: `%APPDATA%\Maison\airllm\sidecar.py` (shipped inside the exe
as an asset and written out on install), started by maison on `127.0.0.1` on a free port, stopped after idle
(default 10 min) and on exit.

- It serves Ollama's wire format: `POST /api/chat` (NDJSON stream, `message.content`, `done`, `prompt_eval_count`,
  `eval_count`), `GET /api/tags` and `POST /api/show` (name, context length). `OllamaChatBackend` therefore works
  unchanged; no new `IChatBackend` is needed.
- One model loaded at a time; one request at a time (queued). `GET /maison/status` reports state: not-loaded,
  splitting-layers, loading, ready, error, and layer progress.
- Chat template comes from the model's tokenizer (`apply_chat_template`). Qwen thinking output is passed as
  `message.thinking` to match Ollama.
- Images are not supported on AirLLM models; the chat disables attach for them and says why.

### 2. Install and environment

- Settings → Big models: the switch, disk use, and a per-model list with delete.
- Enabling downloads a pinned embedded Python (python.org embeddable zip, SHA-256 checked) or uses `uv`, creates a
  private venv under `%APPDATA%\Maison\airllm\venv`, and `pip install`s `airllm` and a CUDA build of `torch` (about
  2–3 GB). Progress is shown like the Ollama install. No system Python is used or changed.
- CPU-only PCs: allowed, but the page warns it will be very slow. No NVIDIA GPU means no `bitsandbytes`; compression is
  offered only when it imports.
- Disabling stops the sidecar, hides the models, and offers to delete the venv and layer shards.

### 3. Model storage and picker

- A small catalog (`AirLlmCatalog`) of known-good HF repos (for example `Qwen/Qwen3-235B-A22B`, `Qwen/Qwen2.5-72B-Instruct`),
  with size on disk (original plus split layers) and a warning before download. Any other HF repo id can be added by name.
- Models store under a folder the user picks (default `%APPDATA%\Maison\airllm\models`); this follows the existing
  "move all models to a bigger drive" idea in `ModelStorage.cs`.
- The first load of a model splits it into layer shards (long, once). Chat shows "Preparing big model" with progress.
- `ChatEnvironment.PoolUrlFor` is the only routing change: for an AirLLM model it returns the sidecar URL.
  The picker marks these "Big · slow".
- Phone portal Chat gets the same models; it already goes through `ChatHub`.

### 4. Component updates (AirLLM)

- New `ComponentUpdates` service, same style as `UpdateCheck`: at start-up (at most once a day) read the latest
  `lyogavin/airllm` release from GitHub's releases API and compare with `pip show airllm` in the venv.
- Settings → Updates lists "AirLLM 2.x → 3.y available" with an Update button and a "keep AirLLM up to date" toggle.
- Updates are limited to a tested range: maison's code carries `AirLlmMin`/`AirLlmMax`. A newer release outside the
  range is shown but not auto-installed.
- Before updating, the old version is recorded; if a smoke check fails after the update (sidecar starts and answers
  `/api/tags`), maison reinstalls the old version and tells the user.
- Only public APIs are contacted, with a generic user agent. Nothing about the PC is sent.

### 5. maison auto-update

- Extends `UpdateCheck`/`UpdateInfo` (already finds the release exe and notes). New toggle "Install updates
  automatically", off by default; without it today's button behaviour stays.
- Flow: download the release exe to `%APPDATA%\Maison\updates\maison-<v>.exe.part`, verify SHA-256 against the value
  in the release notes (the release process already puts it there), rename to `.exe`. At next exit or on "Restart to
  update", a tiny helper (the same exe started with `--apply-update`) waits for maison to exit, replaces the exe,
  keeps the old one as `maison.old.exe`, and starts the new one.
- If the new version fails to start within 30 s, or exits with a crash, the helper restores `maison.old.exe`.
- Refuses to update while a terminal session or chat is busy, unless the user clicks "Restart now".
- The SHA-256 protects against corrupt downloads, not against a compromised GitHub account or release. Code signing
  would be needed for that; out of scope here, stated in the README.

## Risks

- **Speed.** Seconds per token. Honest labels and a "this will be slow" screen before the first message.
- **Newest Qwen models** may not be supported by AirLLM yet; the catalog only lists models checked by hand.
- **Windows dependencies** (`torch` CUDA wheels, `bitsandbytes`) may fail on some PCs. Install shows the real pip
  error and a "Repair" button.
- **Disk.** Original plus split weights can be several hundred GB. Show required space and refuse when not available.
- **Self-update on Windows** (locked exe, antivirus). The helper process and `.old` copy cover this; test with the
  `--update` self-test using `MAISON_UPDATE_URL`.
- **No GPU testing by the author.** The self-test uses a stub sidecar (a Python script speaking the same wire format
  with canned replies) and a tiny CPU model if one is available. A real big-model chat must be run on a GPU PC
  before release.

## Testing

- `--airllm` self-test: stub sidecar start/stop, idle shutdown, routing (an AirLLM model uses the sidecar URL, an
  Ollama model doesn't), NDJSON parsing through `OllamaChatBackend`, install-failure messages, update-range logic.
- `--update` self-test extended: download to `.part`, hash mismatch rejected, swap, rollback when the new exe exits
  at once.
- Screenshots of the new Settings sections.

## Decisions to confirm

- Embedded Python vs `uv` for the venv (leaning embedded Python: fewer moving parts, one download).
- Idle timeout for the sidecar (10 min).
- Whether auto-update of maison stays opt-in (recommended) or is on by default.
