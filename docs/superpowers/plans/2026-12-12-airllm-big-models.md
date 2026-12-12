# Big models (AirLLM) and auto-update — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans. Steps use checkbox (`- [ ]`) syntax.

**Goal:** An opt-in switch that installs AirLLM so Chat can use big models, an AirLLM update check with rollback, and opt-in self-update of maison.

**Architecture:** AirLLM runs in a Python sidecar (private venv) that speaks Ollama's `/api/chat` wire format, so `OllamaChatBackend` is reused. Only `ChatEnvironment.PoolUrlFor` routes AirLLM models to the sidecar URL. Updates extend `UpdateCheck`.

**Spec:** `docs/superpowers/specs/2026-12-12-airllm-big-models-design.md`

## Global constraints

- Nothing Python-related is downloaded unless the user turns the switch on. Default setup is unchanged.
- Never touch the user's system Python, PATH, `~/.claude` or `~/.qwen`. Everything lives under `AppConfig.Folder\airllm` (respects `MAISON_CONFIG_DIR`).
- No unit-test project (see `AGENTS.md`): tests are self-test flags (`--airllm`, extended `--update`) run with `MAISON_CONFIG_DIR` set to a scratch folder.
- Auto-update of maison is off by default. AirLLM auto-update is off by default.
- Don't reformat code you aren't changing. Keep README (user terms) and `docs/DEVELOPING.md` (technical) in step.
- Do not test on the owner's GPU. A real big-model chat is a release gate for someone with a GPU PC.

## Task 1: Settings and state

**Files:** `src/Models/Models.cs`, `src/Views/SettingsView.xaml(.cs)`

- [ ] Add to the settings class: `AirLlmEnabled`, `AirLlmAutoUpdate`, `AirLlmModelsFolder`, `AirLlmIdleMinutes` (default 10), `AutoUpdateMaison` (default false), `AirLlmInstalledVersion`.
- [ ] Add a "Big models" section to Settings (Advanced): switch, disk use, link to the model list. Add an "Updates" rows for the two auto-update toggles. Use `__` for literal underscores in XAML text.
- [ ] Build: `dotnet build src -c Release`. Expected: no errors.

## Task 2: Embedded sidecar script

**Files:** `src/Assets/airllm/sidecar.py`, `src/Maison.csproj` (embed as resource)

- [ ] Write the sidecar: stdlib `http.server` on `127.0.0.1:<port>`; endpoints `/api/chat` (NDJSON), `/api/tags`, `/api/show`, `/maison/status`; one model, one request at a time; template via `tokenizer.apply_chat_template`; stream tokens with a `TextIteratorStreamer`-style loop; map reasoning text to `message.thinking`; return `prompt_eval_count`/`eval_count`; idle shutdown by argument.
- [ ] Add a `--stub` mode returning canned replies with no torch import, for self-tests.
- [ ] Embed the file; confirm it is in the exe via the self-test later.

## Task 3: Python environment installer

**Files:** `src/Services/AirLlm/AirLlmInstaller.cs` (new), `src/Services/Installer.cs` (reuse its download and progress helpers)

- [ ] Download the pinned embeddable Python zip, verify SHA-256 (pin URL and hash as constants), extract to `airllm\python`, enable `site`, bootstrap `pip`, create `airllm\venv`.
- [ ] `pip install airllm==<AirLlmMin..Max range pin> torch` (CUDA index when an NVIDIA GPU is found by `SystemProbe`, CPU otherwise). Stream pip output to the progress UI; on failure show the last pip error and a "Repair" action.
- [ ] Refuse when free disk is below the required space; write `AirLlmInstalledVersion` from `pip show airllm`.
- [ ] Disable path: stop sidecar, optionally delete venv and shards after a confirm dialog naming the size.

## Task 4: Sidecar manager

**Files:** `src/Services/AirLlm/AirLlmSidecar.cs` (new)

- [ ] Start the venv's python with `sidecar.py --port <free> --idle <min>`; wait for `/maison/status`; expose `BaseUrl`, `State`, `Progress`.
- [ ] Start lazily on first chat with an AirLLM model; kill on app exit and on idle; restart once on crash then surface the error.
- [ ] Keep the child in a Windows Job Object so it dies with maison.

## Task 5: Model catalog and storage

**Files:** `src/Services/AirLlm/AirLlmCatalog.cs` (new), `src/Services/ModelStorage.cs`, `src/Views/ModelsView.xaml(.cs)`

- [ ] Catalog of hand-checked HF repos with size on disk (original + split layers) and a "big, slow" label; allow any repo id by name.
- [ ] Models page: "Big models" tab with install (progress), delete and disk use, only visible when `AirLlmEnabled`.
- [ ] Extend the model folder move to include `AirLlmModelsFolder`.

## Task 6: Chat routing

**Files:** `src/MainWindow.xaml.cs` (where `ChatEnvironment` is built), `src/Services/Chat/ChatHub.cs`, `src/Assets` chat page picker

- [ ] `PoolUrlFor`: if the conversation's model is an AirLLM model and the sidecar is enabled, return `AirLlmSidecar.BaseUrl` (starting it first); otherwise unchanged.
- [ ] Chat page: list AirLLM models in the picker as "Big · slow"; show a one-time "this will be slow" notice; show "Preparing big model" with progress from `/maison/status`; disable image attach for these models with a reason.
- [ ] Confirm the portal (phone) chat works through the same hub with no extra code.

## Task 7: AirLLM component updates

**Files:** `src/Services/AirLlm/ComponentUpdates.cs` (new), `src/Views/SettingsView.xaml(.cs)`

- [ ] Once a day at start-up, read `https://api.github.com/repos/lyogavin/airllm/releases/latest` (generic user agent, same pattern as `UpdateCheck`) and compare with the installed version; support `MAISON_AIRLLM_UPDATE_URL` for tests.
- [ ] Settings → Updates row with an Update button. Auto-install only when the toggle is on and the version is inside `AirLlmMin..AirLlmMax`.
- [ ] Update procedure: record old version, `pip install airllm==<new>`, smoke check (sidecar starts, `/api/tags` answers); on failure `pip install airllm==<old>` and tell the user.

## Task 8: maison self-update

**Files:** `src/Services/UpdateCheck.cs`, `src/Services/SelfUpdater.cs` (new), `src/App.xaml.cs` (`--apply-update`), title-bar update button

- [ ] Download `DownloadUrl` to `updates\maison-<v>.exe.part`; read the SHA-256 from the release notes (`UpdateInfo.Notes`); on mismatch delete the file and report; on match rename to `.exe`.
- [ ] `--apply-update <new> <target> <pid>`: wait for pid to exit, copy the current exe to `maison.old.exe`, replace, start the new exe; if it exits within 30 s, restore the old one.
- [ ] Trigger: when `AutoUpdateMaison` is on, download in the background and apply at next exit; otherwise the title-bar button offers "Download and restart". Refuse silently-timed restarts while a terminal or chat is busy.
- [ ] Without a hash in the notes, fall back to today's behaviour (open the release page).

## Task 9: Self-tests

**Files:** `src/Services/AirLlm/AirLlmSelfTest.cs` (new), `src/Services/PortalSelfTest.cs` style, `docs/DEVELOPING.md`

- [ ] `--airllm`: stub sidecar start, chat stream through `OllamaChatBackend`, idle shutdown, routing (AirLLM model gets sidecar URL, Ollama model does not), install-failure message, update range logic (in/out of range, rollback path with a failing stub).
- [ ] Extend `--update`: local server serving a fake release and exe; hash mismatch rejected; swap and restart; rollback when the new exe exits at once.
- [ ] `.\build.ps1 -Test`: confirm `SELF-TEST OK`, then run the new flags; look at the Settings screenshots.

## Task 10: Docs and release prep

- [ ] README: user-facing "Big models" and "Updates" sections (what and why, not how); state that big models are slow and Chat-only.
- [ ] `docs/DEVELOPING.md`: sidecar, wire format, folders, ports, update flow, new files in the layout table.
- [ ] `THIRD-PARTY-NOTICES.md`: Python, torch, airllm and licences.
- [ ] Release gate (outside this plan): a real big-model chat on a GPU PC before tagging.
