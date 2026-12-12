# Developing maison

For building, testing and changing maison. Using it? See the [README](../README.md).
AI coding agents: [`AGENTS.md`](../AGENTS.md) has the short version of this page.

## Build

### What you need
- Windows 10 or 11 (64-bit).
- The [.NET 10 SDK](https://dotnet.microsoft.com/download): `winget install Microsoft.DotNet.SDK.10`
- [Git](https://git-scm.com/): `winget install Git.Git`

### Build
```powershell
git clone https://github.com/GreggsNBacon/qwen-maison.git
cd qwen-maison
.\build.ps1
```
This makes **`dist\maison-<version>.exe`**, one self-contained file you can copy anywhere. The script prints `BUILD OK`
with the file's path, size and SHA-256, or `BUILD FAILED` with the reason (exit code 0 or 1). The first build downloads
packages and takes a few minutes; later ones take about a minute.

- If PowerShell says running scripts is disabled: `powershell -ExecutionPolicy Bypass -File .\build.ps1`
- The version is `<Version>` in `src\Maison.csproj`; the published exe is named after it. A plain `dotnet build` keeps
  the name `maison.exe`.
- Without the script: `dotnet publish src -c Release -o dist` does the same build.
- Settings live in `%APPDATA%\Maison\config.json` (set `MAISON_CONFIG_DIR` to use another folder). Settings from the
  older "Qwen Local Launcher" build are migrated automatically.

### With an AI agent (Qwen Code, Claude Code, …)
[`AGENTS.md`](../AGENTS.md) tells coding agents how to build and test, and the project's rules. Qwen Code reads it
automatically, and Claude Code reads it through `CLAUDE.md`. Open the cloned folder as the working folder (in maison:
**Change folder** in the simple view, or **Working folder** on the Dashboard) and ask, for example:

> Build maison and run the self-test.

The agent runs `.\build.ps1 -Test` and tells you where the exe is. Building takes a couple of minutes, so let it run.

## Test
`.\build.ps1 -Test` builds and then runs the self-test below with a throwaway settings folder. A window opens for about a
minute, screenshots of every page land in `dist\selftest\`, and the script prints `SELF-TEST OK`.

### Self-test
`maison-<version>.exe --selftest <dir> [--pull <model>] [--term <folder>] [--simple] [--accent] [--toast] [--launchopts] [--jitter <folder>] [--portal <password>]`
screenshots every page, writes `selftest.txt` and exits. Set `MAISON_CONFIG_DIR` to a scratch folder so your real
settings aren't touched.
- `--pull` installs a model through the Models page and then removes it.
- `--term` opens Claude Code, Qwen Code and PowerShell tabs, then checks that typing through xterm.js reaches the shell,
  a pop-out mirror shows the same history and its input reaches the shell, Ctrl+V pastes exactly once, idle
  notifications fire once per request, and Claude Code starts without the auto-mode warning.
- `--simple` checks the simple view and the title-bar Advanced switch.
- `--accent` checks that changing the accent recolours switches live.
- `--toast` checks that in-app messages are drawn above a terminal (asks Windows which window owns those pixels).
- `--launchopts` edits Settings → Start commands through its controls and checks the preview, the saved settings and the
  real launch, then resets.
- `--pool <port:code,...>` tests the AI pool against AI PCs started on this machine with `--pool-host` (no window; give
  each its own `MAISON_CONFIG_DIR` with `ShareAi`/`PoolPairCode` set, and `MAISON_POOL_PORT`). Checks discovery, pairing
  (and a wrong code), routing through the relay, two sessions spreading over two PCs, moving off a PC another client keeps
  busy, the agents list, a bad key (401) and a remote install. Progress goes to `pool-progress.txt` as it runs.- `--update` asks GitHub's releases API for real, as this version and as 0.0.1, checks the title-bar button appears and
  hides again, and the version comparison rules (`MAISON_UPDATE_URL` points the check at another URL).
- `--autostart` flips Settings → Start with Windows through its switches and reads the Run key, including repointing an
  entry whose exe was deleted. Set `MAISON_RUN_NAME` (e.g. `maison-selftest`) so it uses a test entry, not the real one.
  `--minimized` (what the start-up entry passes) reports the window state as `WINDOW:`.
- `--jitter` records every frame Qwen Code sends while it streams a long answer (`jitter-frames.txt`).
- `--portal` runs the web portal over real HTTPS and checks login (username, password, two-step codes), cookies, lockout, origin checks, state, launching and
  the mirrored terminal WebSocket.

There are no unit tests; the self-test is the test suite.

## How it works

**Launching agents.** Every session gets its own environment, so the user's normal tools are never reconfigured.
- Claude Code: `ANTHROPIC_BASE_URL=http://127.0.0.1:11434` and `ANTHROPIC_AUTH_TOKEN=ollama`, with every model slot
  mapped to the local model. Ollama serves the Anthropic Messages API natively.
- Qwen Code: `qwen --auth-type openai --openai-base-url http://127.0.0.1:11434/v1 ...`.
- Permissions: maison always passes an explicit mode (`claude --permission-mode …`, `qwen --approval-mode …`). Claude
  Code's *auto* mode isn't offered: its safety check runs on Anthropic's servers, which aren't reachable through Ollama.
- Context window: a size other than Ollama's default is set by creating a settings-only `<model>-ctx64k` variant.
  The default is "Model maximum" (`Launcher.ModelMax`): the model's own `*.context_length` from `/api/show` (via the pool relay when the
  pool is on), cached per model by `MainWindow.ContextFor` and awaited before a launch. Reply length is a quarter of the window, 4K–64K.
  maison 0.0.9 moved the old fixed-64K default to this once (`ContextMaxMigrated`); a 64K picked afterwards stays. With the pool on,
  the dashboard names the AI PCs (`PoolWhere`), not the relay's 127.0.0.1 address.
- Token limits: Claude Code and Qwen Code assume a 200K window for models they don't know, so on a 32K/64K local model
  they ran until Ollama's window overflowed. maison tells each the real window (`CLAUDE_CODE_MAX_CONTEXT_TOKENS`; for
  Qwen Code a per-session settings file in `%APPDATA%\Maison\qwen` via `QWEN_CODE_SYSTEM_SETTINGS_PATH`) and caps
  replies at a quarter of it, so they compact in time. The real window is the chosen variant's size, else the loaded
  model's (`/api/ps`), else Ollama's default from its log.
- Settings → Start commands exposes every flag and variable, with a live preview of the exact command.
- Web tools for Qwen Code: the same per-session settings file carries `mcpServers` (`Launcher.QwenMcpServers`), so the
  user's own settings stay untouched. `maison-browser` is Playwright MCP (`npx @playwright/mcp`, `--browser msedge --headless
  --isolated`: system Edge, throwaway profile, no browser download); it is left out when Node or Edge is missing.
  `maison-reader` is `maison.exe --mcp-reader` (`ReaderMcp`, newline-delimited JSON-RPC, one `read_url` tool that returns
  clean text in pages), marked `trust` because it only reads. The settings file is now written whenever either is on, even
  if "tell the agent the context window" is off. Verify with `qwen mcp list` and `QWEN_CODE_SYSTEM_SETTINGS_PATH`.

**AI pool** (`src/Services/Pool`). Ports: 11435 (pool service, HTTPS), 11436 (discovery, UDP), 11437 (relay, 127.0.0.1).
- *AI PC* (`PoolHost`, on while `ShareAi`): Kestrel over HTTPS with the portal's self-signed certificate, home-network
  addresses only. Answers `MAISON-DISCOVER` broadcasts and `GET /maison/hello` with its id/name/port. `POST /maison/pair`
  swaps the 6-digit code (5 wrong tries lock that address out for 10 minutes) for a random key; only its SHA-256 is stored
  (`PoolClients`). With a key: `/maison/info` (GPU, models, loaded models, active requests, agents seen, current job),
  `/maison/pull`, `/maison/delete`, `/maison/setup` (install Ollama if needed, start it, pull the recommended model), and
  everything else is proxied, streamed, to the local Ollama, which stays on 127.0.0.1. Requests carry `X-Maison-Agent` /
  `X-Maison-Session` so the AI PC can list who is using it.
- *Using the pool* (`AiPool`, `PoolRelay`): discovery is a broadcast on every IPv4 interface plus a scan of the local
  subnets (up to /22) for port 11435. Pairing pins the AI PC's certificate thumbprint. Status of every member is polled
  every 2 s. `OllamaClient.UsePool` points maison at the relay; each Claude/Qwen session gets its own relay address
  (`/s/<id>`, see `Launcher.Plan.Url`). Per request the relay picks: the session's PC if it isn't busy with someone
  else's work, else a free PC that has the model (loaded first, then least used, then biggest GPU), else queues on the
  least busy; a PC that fails to connect is skipped and the same request tried on the next. `/api/tags` and `/api/ps` are
  the union of the members; `/api/create` (context variants) runs on every member with the base model, and missing
  variants are created on the fly. In the pool "Ollama default" context means 32K so every PC gives the same window.
- *This PC's models with the pool on*: the Models page always talks to the local Ollama (`OllamaClient` calls with
  `local: true`) for listing, installing and deleting. The Dashboard's pickers are the relay's list plus the local one, as
  `MainWindow.ModelChoice` items labelled from `AiPool.OtherPcsWith`. Before the first status poll the relay knows no
  models, so the Dashboard and Models page wait for one `AiPool.RefreshAsync` when `AiPool.AllChecked` is false.
- *Switches*: "use the pool" is `UseRemoteAi` (`IShell.SetUsePoolAsync`), "include this PC" is `PoolIncludeThisPc`
  (`IShell.SetIncludeThisPcAsync`). Each is shown in several places (title bar, Dashboard, Pool page, Settings), and
  `MainWindow.SyncPoolToggles` keeps the window's own copies in step.
- *Sharing* (`AiSharing`): one elevated PowerShell script opens TCP 11435 and UDP 11436 for `LocalSubnet` and
  `100.64.0.0/10` on Private/Domain, disables Windows' broad "allow ollama.exe from anywhere" rules, and optionally marks
  Public networks Private.
**Big models (AirLLM)** (`src/Services/AirLlm`, `src/Assets/airllm/sidecar.py`, opt-in, Settings → Big models).
- *Environment*: `AirLlmInstaller` downloads a pinned `uv` (`AirLlm.UvVersion`, SHA-256 from the release's `.sha256` file) into
  `<config>\airllm\bin`, makes `<config>\airllm\venv` (Python from uv, cached in `airllm\python`), then installs torch
  (CUDA 12.8 wheels when `nvidia-smi` answers) and `airllm>=Min,<MaxExclusive`. Everything stays under `<config>\airllm`;
  `UV_*`/`HF_HOME` are set per process. Models live in `AirLlmModelsFolder` (default `airllm\models\hf`); AirLLM keeps its layer
  shards inside the snapshot, so deleting the model folder removes both.
- *Sidecar*: `sidecar.py` is embedded, extracted on start and run by `AirLlmSidecar` on a free `127.0.0.1` port, one model and one
  request at a time. It speaks Ollama's wire format (`/api/chat` NDJSON incl. `thinking`, `/api/tags`, `/api/show` with
  `airllm.context_length` = `--max-seq-len`, `/maison/status`) so `OllamaChatBackend` is reused unchanged. Request bodies may be
  chunked (.NET sends them that way). It exits after `AirLlmIdleMinutes` idle and when maison exits (`App.OnExit`). `--stub`
  answers with canned text and imports no torch.
- *Routing*: `AirLlmRouting.Wrap(ChatEnvironment)` — when `AirLlm.ChatActive` (enabled, installed, a model picked) `Model()` starts the
  sidecar and returns its URL/model/`AirLlmContext`, `PoolUrlFor` returns the sidecar URL and `HasVision` is false; otherwise the
  inner environment is used. `ModelTitle` is false too: a model-written title takes a big model minutes and the next message would
  wait behind it, so the title is the first words of the message. `ChatService.Start` applies `Wrap`. Claude Code and Qwen Code never use it.
- *Suggestion*: `AirLlm.Recommended` (NVIDIA GPU under 7.5 GB, i.e. below an 8 GB card). `SuggestBigModelsAsync` asks once
  (`AirLlmSuggested`) and Settings → Big models shows a "Recommended" line. Neither installs or enables anything.
- *AirLLM updates*: `ComponentUpdates` compares `AirLlmInstalledVersion` with the latest `lyogavin/airllm` GitHub release
  (`MAISON_AIRLLM_UPDATE_URL` overrides, for tests). Only versions in `AirLlm.Min..MaxExclusive` install automatically
  (`AirLlmAutoUpdate`); after an update the sidecar must start and answer, otherwise the old version is reinstalled.
- *Self-test*: `maison.exe --selftest <dir> --airllm <python.exe>` (use the published exe; scratch `MAISON_CONFIG_DIR`) tests the stub sidecar,
  routing, update rules and the self-update swap and rollback. It doesn't download or run a real model.

**maison updates** (`UpdateCheck`, `SelfUpdater`). `UpdateCheck` reads the latest non-pre-release GitHub release. With *Install
updates automatically* (`AutoUpdateMaison`) or when the title-bar button is clicked, `SelfUpdater.StageAsync` downloads the exe to
`<config>\updates`, checks it against the 64-hex SHA-256 in the release notes (no checksum there: the button just opens the release
page) and records it in `pending.txt`. When maison exits (`App.OnExit`), the staged exe is started as `--apply-update <staged> <target> <pid>`:
it waits for the old process, moves the old exe to `maison.exe.old`, copies itself over, starts it and, if that exits non-zero within
30 s, puts the old one back. The checksum catches broken downloads only; there is no code signing.

**Chat** (`src/Services/Chat`, `src/Assets/chat`, `src/Controls/ChatViewer.cs`, `ChatPanel.cs`, `src/MainWindow.Chat.cs`).
- `ChatHub` (one per app, via `ChatService`) owns conversations and replies in progress; `ChatStore` keeps one JSON file per
  chat under `<config>\chats`; `ContextFitter` trims to the model's window; `DocumentReader` reads PDF, Word, text, images and links.
- The page is one HTML/JS app. In the app it runs in WebView2 from the virtual host `https://chat.maison.internal/` (a secure
  origin, so the microphone works); on a phone it is `/` of the portal and talks over `/ws/chat` (cookie and same-origin
  checked; `/pc` is the old PC page). Both speak the JSON protocol in `ChatLink`.
- The environment is built in `MainWindow.StartChat`: the Dashboard's model and window, one AI-pool relay address per chat,
  and `AirLlmRouting.Wrap` (added by `ChatService.Start`) for big models.
- Voice: the page records 16 kHz mono WAV; `Speech` transcribes it with Whisper.net (CPU). The model downloads to
  `%LOCALAPPDATA%\Maison\whisper` on first use; the native runtime is embedded in the exe and unpacked there too.
- Self-test: `--chat` (sends a real message if a model is installed, screenshots the page); `--simple` checks the simple view
  opens on the chat. Unit tests: `dotnet test tests\Maison.Tests`.
- With `AirLlmEnabled` and `AirLlmActiveModel` set in the scratch config, `--chat` talks to the big-model engine, sends a second
  message and reports `bigEngine` and `secondAnswered`. Set `MAISON_AIRLLM_PYTHON` to any `python.exe` to use the stub engine.

**Terminals.** Each tab is a Windows pseudo console (ConPTY) drawn by xterm.js (WebGL) in WebView2, so full-screen TUIs
behave as in Windows Terminal. Sessions live in `TerminalHub` and any number of viewers attach (tabs, pop-outs, the phone
portal). Output is sent in whole frames: the hub waits for a pause and holds longer while a redraw is unfinished
(an open synchronized-output block, a screen clear and reprint, or a repaint with the cursor hidden). Idle detection is
armed by Enter and fires once per request.

WebView2 draws above every WPF element in its window, so in-app messages are hosted in a separate owned, transparent
window (`ToastWindow`).

**Stats.** CPU and RAM from Windows, GPU from `nvidia-smi`, per-app GPU memory and GPU engine use from the Windows
"GPU Process Memory" / "GPU Engine" performance counters. The AI's share is Ollama's processes (`ollama`,
`llama-server`); AI power is estimated from its share of GPU load.

**Accent colour.** WPF UI builds control brushes from the accent once, so maison re-tints every theme brush that matches
an accent shade when the accent changes.

**Phone portal security.**
- HTTPS only, with a self-signed certificate kept in the Windows certificate store.
- Sign-in is username + password (+ optional TOTP code). Usernames are case-insensitive; the password hash always runs and the error never says which part was wrong.
- Two-step: RFC 6238 TOTP (SHA-1, 30 s, 6 digits, ±1 window) in `Totp`; the secret is stored DPAPI-encrypted (`PortalTotpSecret`), a code can't be reused (`PortalTotpLastStep`), and it's only switched on after the user types back a valid code. Enabling it or changing the username/password signs every device out.
- Windows Firewall: `PortalFirewall` keeps a port-based rule (`maison web portal`: Private+Domain, LocalSubnet + 100.64/10; any address only when internet access is on). Windows' automatic per-exe rules are often Public-only, which silently blocks phones on a Private network. Settings checks the rule and the network category and offers a one-click admin fix.
- Password stored only as a salted PBKDF2-SHA256 hash (600,000 rounds); changing it signs every device out.
- Remembered devices: a random 256-bit token in an `HttpOnly; Secure; SameSite=Strict` cookie; only its SHA-256 is stored.
- 5 wrong passwords lock that address out for 15 minutes, with a global cap of 30 failures an hour.
- Origin checks on every change and on terminal WebSockets, and a strict Content-Security-Policy.
- Internet connections refused by default (LAN plus VPN ranges such as Tailscale's 100.64/10 only).
- A random port per PC, picked on first run.
- Standard ports: `PortalFriendlyAddress` (default on) makes Kestrel also listen on 443 (https) and 80 (redirect to https only); if
  either is taken the portal falls back to its own port and says so. The firewall rule covers TCP port,443,80. maison 0.0.8/0.0.9
  also ran an mDNS responder for `maison.local`; it was removed because Android resolvers don't do mDNS for browsers. The short name is
  now the Windows computer name: Settings can rename the PC to `maison` (`Rename-Computer`, elevated, restart needed), after which the
  router's DNS (which registers DHCP clients' names) and Windows' own NetBIOS/LLMNR resolve `maison`. Existing certificates are not
  reissued (paired PCs pin them), so only new ones carry the `maison` name.
- Plain http on the TLS ports: `PlainHttpRedirect` (a Kestrel connection middleware placed before `UseHttps`) peeks at the first byte; a TLS
  hello (0x16) carries on, anything else gets a 307 to `https://<Host header><path>` (host validated, 400 otherwise). Without it a phone that
  types `ip:port` with no scheme sends http to a TLS port and just reports "can't be reached".
- `PortalDiag` records the last connection and page load from another device; Settings shows it under the QR code. `PortalNet.PreferredAddress()`
  (the adapter with the default gateway, never 169.254.x.x) is what the QR code and the first listed address use. With
  "Allow connections from outside" on, `PublicIp` (api.ipify.org, cached 10 minutes, never called otherwise) supplies the public
  address for the QR code and the address list; localhost is never listed.
- Install as app: `/manifest.webmanifest`, `/sw.js` (no-op fetch handler, caches nothing) and `/pwa/*.png` are served without sign-in; they
  hold nothing private. Browsers only offer a real install over a *trusted* certificate, so Settings can load the user's own `.pfx`
  (`PortalCertPfxPath`, password DPAPI-protected). The images are drawn by `branding/make-portal-assets.ps1` (from
  `branding/render-portal.html`) so the fonts are baked in and phones don't need Segoe UI.

## Project layout
| Path | |
|---|---|
| `build.ps1` | Builds `dist\maison-<version>.exe`; `-Test` also runs the self-test |
| `AGENTS.md`, `CLAUDE.md` | Build/test instructions and project rules for AI coding agents |
| `src/Services/OllamaClient.cs` | Ollama REST API (version, tags, ps, create, pull with progress, generate, delete), context detection |
| `src/Services/SystemProbe.cs` | Install/runtime checks, nvidia-smi, fresh PATH lookup, start/stop/repair |
| `src/Services/Installer.cs` | Fresh-PC installers (Ollama, Claude Code, Node.js, Qwen Code) |
| `src/Services/ModelCatalog.cs` | Curated Qwen models, VRAM fit estimate, per-PC recommendation |
| `src/Services/Launcher.cs` | Per-session environment, Qwen Code settings file and commands; external terminal launch |
| `src/Services/PseudoConsole.cs` | ConPTY wrapper |
| `src/Services/TerminalHub.cs` | Shared sessions: process, history, frame batching, idle detection, size control |
| `src/Services/TermLink.cs`, `TerminalPage.cs` | One viewer ↔ session protocol; the xterm.js page (app and portal) |
| `src/Services/StatsService.cs`, `HealthAdvice.cs` | CPU/RAM/GPU and per-app VRAM/GPU polling; the VRAM-crowding warning |
| `src/Services/AppServices.cs` | Version, accent theming, idle notifications |
| `src/Services/AutoStart.cs` | Start with Windows: the `HKCU\…\Run` entry, repointed if its exe was deleted |
| `src/Services/SelfUpdater.cs` | Downloads, verifies and swaps in a new maison exe (see **maison updates**) |
| `src/Services/AirLlm/` | Big models: `AirLlm` (paths, catalog), `AirLlmInstaller`, `AirLlmSidecar` + `AirLlmRouting`, `ComponentUpdates`, `AirLlmSelfTest` |
| `src/Services/UpdateCheck.cs` | Compares this version with the latest GitHub release (title-bar button, Settings → Updates) |
| `src/Services/AiSharing.cs` | Making this PC an AI PC: firewall rules, starting/stopping the pool service |
| `src/Services/Pool/` | AI pool: `PoolHost` (AI PC service), `AiPool` (discovery, pairing, status), `PoolRelay` (routing), `PoolProtocol` |
| `src/Views/PoolView.xaml(.cs)` | The Pool page (the AI pool) |
| `src/Views/SettingsWindow.cs` | Settings from the simple view: borrows the one `SettingsView` from the main window (WebView2 would cover it in-window) and hands it back on close or on switching to Advanced (`MainWindow.ShowSettings`) |
| `src/Services/WebPortal.cs`, `PortalSecurity.cs` | Phone portal (Kestrel HTTPS + WebSockets), auth, TOTP, firewall, cert, public address |
| `src/Services/QwenExtensions.cs`, `ModelStorage.cs` | Extension marketplaces, parsing `qwen extensions list`, update checks; moving the model store |
| `src/Services/ReaderMcp.cs` | The built-in page reader: `maison.exe --mcp-reader`, an MCP server on stdin/stdout |
| `src/Controls/TerminalViewer.cs` | A WebView2 view onto a shared session (tabs and pop-outs) |
| `src/Controls/ArcGauge.cs` | Animated arc gauge with the AI's share |
| `src/Services/Chat/` | The chat: hub, store, protocol (`ChatLink`), context fitting, documents, voice (`Speech`) |
| `src/Assets/chat/` | The chat page (HTML, CSS, JS, vendored marked and DOMPurify) |
| `src/Views/` | Simple view, Models, Setup, Terminals, System, Extensions and Settings pages; toast window |
| `src/Models/Models.cs` | Settings (`AppConfig`, `LaunchOptions`) and small data types |
| `src/MainWindow.xaml(.cs)` | Shell, title bar, sidebar, Dashboard and the self-test (WPF-UI 4.3) |
| `src/Assets/terminal/` | xterm.js 6.0 + addons (MIT), embedded |
| `src/Assets/brand/` | App icon (`maison.ico`, all sizes) and logos |
| `branding/` | Logo source, `make-assets.ps1` to regenerate the icon and logos, and [brand notes](../branding/README.md) |

## Releasing

Releases are what the update check sees: it reads the latest (non-pre-release) release's tag (`v<version>`) and offers
it when it's higher than the running version, so tag releases `v<Version>` and attach the `maison-<version>.exe`.

1. Bump `<Version>` in `src/Maison.csproj`, then `.\build.ps1 -Test`.
2. Commit and push, then
   `gh release create v<version> dist\maison-<version>.exe THIRD-PARTY-NOTICES.md --title "maison <version>"`, with the
   SHA-256 from the build output in the notes.
