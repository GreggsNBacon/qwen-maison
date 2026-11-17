# maison Chat — design

Date: 2026-11-16 · Status: ready for owner approval

## Why

maison exists so the owner's friends can get AI running on their own PCs without fighting setup. Today, once setup
finishes, they land in a Qwen Code terminal: a coding agent, full of permission prompts, aimed at developers. Most of
these friends want to *ask things and get answers* (write an email, explain a letter, look at a photo, summarise a
PDF). Some occasionally want the AI to act on their PC, but that is the minority and not the first goal.

maison Chat is a friendly, private chat built into maison that becomes the first thing a non-technical person sees.

## Goals

- After setup, the simple view opens on a friendly chat that anyone can use without explanation.
- Answers questions about things the user gives it: typed text, voice, images/screenshots, PDFs, Word and text files,
  web links.
- Conversations are saved on the PC and can be found, renamed and deleted.
- The same chat (and the same history) works from the phone portal.
- Looks like maison and follows the user's customisation (accent colour, text size).
- A playful, honest "water" touch that nudges the user to drink water.

## Non-goals (this version)

- The chat acting on the PC: no file writes, no shell commands, no autonomous tool use. It only reads what it is given.
- Image generation / editing / animation.
- Semantic code search and VRAM-aware model routing (later; they serve Claude Code / Qwen Code users).
- A light theme for the whole app.

## Anti-goals (would make this a failure even if it works)

- Making setup harder or longer for friends (e.g. requiring Python, Docker or a second big download before they can chat).
- Sending anything off the PC without the chat saying so (pool and links are allowed but always shown, see Decisions).
  No cloud speech recognition (so not the browser's Web Speech API), no telemetry.
- Silently wrong behaviour: cutting a document off without saying so, or overclaiming on the water number.
- Breaking or reconfiguring Claude Code / Qwen Code or the user's own tool settings.

## Constraints

- maison is C# / WPF on .NET 10 with WPF-UI 4.3, shipped as one self-contained exe (`build.ps1`). Keep "one exe, nothing
  else to install" for the chat itself. Large optional assets (the Whisper speech model) download on first use.
- WebView2 draws above all WPF content in its window (see `AGENTS.md`); overlays must be their own windows.
- Everything runs against Ollama via `OllamaClient.BaseUrl`, which is the local Ollama or the AI pool relay when the pool is on.
- Phone portal security rules in `docs/DEVELOPING.md` stay as they are (auth cookie, same-origin checks, CSP, LAN-only by default).
- New libraries must have permissive licences and be listed in `THIRD-PARTY-NOTICES.md`.
- Repo rules in `AGENTS.md` (README for users, DEVELOPING.md for technical notes, self-test is the test suite).

## Approaches considered

| | Approach | Trade-off | Verdict |
|---|---|---|---|
| **A** | **Chat UI is one HTML/JS page, hosted in WebView2 in the app and served by the portal to phones; C# does the work (Ollama, storage, document extraction, Whisper).** | Needs care to feel native inside WPF; WebView2 airspace rule. | **Chosen.** One UI for PC and phone; Markdown, code blocks, tables, image previews and a mic button are natural on the web; terminals already use the same WebView2 pattern. |
| B | Native WPF chat controls | Most native look, but rich Markdown rendering in WPF is painful, and the phone still needs a web version, so two UIs. | Rejected. |
| C | Bundle an existing chat app (e.g. Open WebUI) | Many features for free, but needs Python/Docker and breaks the one-exe promise. | Rejected (anti-goal). |

The owner left the "how" to Claude; A was Claude's pick and the owner went with it.

## What the user sees (decided with the owner)

Layout "C with sliding sidebar" (mockups in `.superpowers/brainstorm/`, not committed):

- **Header:** maison brand on the left; on the right a status pill (e.g. `● Ready · private · on your PC`; wording follows
  where the AI runs, see Decisions), Settings, and the
  existing Advanced switch. **No stat tiles** in the simple view.
- **Left rail** (about 48 px) with two icon buttons: ☰ and ＋.
  - Clicking ☰ **slides the whole side panel out** (animated width change, about 210 px). As it opens, ＋ grows into a
    full-width **"＋ New Chat"** button filled with the accent colour; under it: "Search chats", then chats grouped
    *Today / Last week / Older*, and a footer line "Saved on this PC only" plus the water total (below). Clicking ☰ again
    slides it back. Open/closed state is remembered.
  - Right-click (long-press on phone) a chat → Rename / Delete (delete asks to confirm).
- **New chat (empty state):** a greeting ("Hi! What can I help with?") and four starter cards that fill the input with a
  prompt or open the file picker: ✍️ Write something · 📄 Explain a document · 📷 Look at a photo · 💡 Help me decide.
- **Conversation:** user messages right-aligned in accent-coloured bubbles; AI replies left-aligned, rendered Markdown
  (headings, lists, tables, code blocks with a copy button). Replies stream in. A Stop button replaces Send while a reply
  is streaming. Attached files show as chips on the user message (images as thumbnails).
- **Input bar:** 📎 attach · text box (Enter sends, Shift+Enter new line) · 🎤 voice · ➤ send. Drag-and-drop files onto
  the window and Ctrl+V of an image both attach.
- **Footer line:** "Nothing you type leaves this PC" (or "…leaves your home" with the AI pool on; see Decisions).
- The simple view's "another app is slowing the AI down" warning (`HealthAdvice.VramWarning`) shows as a banner above the
  chat when it applies.

### Customisation (owner asked for this)

The chat page takes its look from maison's settings and updates live when they change:

- **Accent** (`AppConfig.Accent`, colours in `Theming.Accents`): send button, user bubbles, New Chat button, highlights.
- **Text size:** a new setting "Chat text size" (Small / Normal / Large) in Settings, next to the existing appearance
  options. *(Claude's call: a separate setting rather than reusing `TerminalFontSize`, because a 14 px monospace terminal
  and comfortable reading text want different sizes.)*
- **Theme:** dark, matching maison (the app has no light theme today). Light is out of scope.

## Where it lives

- **Simple view:** once setup is done, the ReadyPanel shows the chat instead of the Qwen Code terminal. "Qwen is ready",
  the four stat tiles, "Change folder" and "New session" are removed from the simple view.
- **Advanced view:** a new **Chat** page in the navigation next to Dashboard and Terminals. The Dashboard's `ollama run`
  **Chat** button (`BtnChat`, `Chat_Click`, launch kind `"chat"`) is removed, along with the "Chat" tab in Settings → Start
  commands and the `"chat"` launch kind everywhere it is accepted (portal `/api/launch`, `TerminalsView` icon, pool agent
  labels). Claude Code and Qwen Code stay on the Dashboard, Advanced only.
- **Phone portal:** after sign-in the chat is the landing page (same page, same history, served by `WebPortal`). The
  existing dashboard/sessions page is reachable from the chat's menu (e.g. a "PC & sessions" item in the side panel).

## How it behaves

### Model

- Uses the Dashboard's selected main model (`MainWindow.BaseMain`, resolved the same way launches resolve it) and its
  context window. No separate model picker in the simple view. *(Claude's call.)*
- Through `OllamaClient.BaseUrl`, so the AI pool is used automatically when it's on. Each conversation gets its own pool
  relay session address (`/s/<id>`, like Claude/Qwen sessions; today the `"chat"` kind is excluded at
  `MainWindow.xaml.cs:829`) so follow-ups land on the same PC and keep its prompt cache. *(Claude's call.)*
- Uses the same context-size variant as launches (`Launcher.EffectiveModel`), so Ollama doesn't load the model twice
  while a Qwen Code session is running. *(Claude's call.)*
- Ollama `/api/chat`, streaming, `keep_alive` long enough (Claude's call: 30 min) that follow-up questions reuse
  Ollama's prompt cache instead of re-reading the conversation.
- If the model's reply includes thinking, show a collapsed "Thinking…" block above the answer that can be expanded.
- The default system prompt is short and friendly (plain language, ask a clarifying question when unsure, say when it
  doesn't know). *(Builder writes the exact text.)*

### Attachments

- **Images** (PNG/JPEG/WebP/GIF first frame; screenshots via Ctrl+V or drag-drop): sent as images to the model (the Qwen
  models maison installs have vision). If the selected model has no vision (`/api/show` capabilities), the chat says so
  instead of sending.
- **PDF:** text extracted with **PdfPig** (Apache-2.0). Scanned PDFs with no text: say "this PDF is a scan; try a
  screenshot of the page" rather than failing silently.
- **Word (.docx):** text via **DocumentFormat.OpenXml** (MIT).
- **Text-like files** (.txt, .md, .csv, .json, source code): read as text.
- If the extracted text does not fit in the model's context window (leaving room for the reply), the chat **tells the
  user** how much of the document was used (e.g. "Only the first 40 of 120 pages fit; ask about a section to focus on
  it") rather than cutting silently. *(Builder decides the exact fitting rule.)*
- Per-file and per-message size limits are the builder's call; they must be stated in the UI when hit.

### Web links

- When a message contains http(s) links, maison fetches each one with the existing reader logic (`ReaderMcp`'s
  fetch + `HtmlToText`, refactored into a shared helper) and adds the page text to the model's input, shown to the user
  as a link chip ("📄 Read: example.com/article"). No model tool-calling: automatic fetching is more reliable with small
  models. *(Claude's call.)*

### Voice

- 🎤 records from the microphone; local **Whisper** (via **Whisper.net**, MIT, wrapping whisper.cpp) turns it into text
  placed in the input box for the user to check and send. Nothing is sent automatically.
- The speech model is not in the exe. The first tap of 🎤 explains and downloads it (about 150 MB, a multilingual
  "base"-class model; Claude's call) into maison's folder with a progress bar.
- On the phone, the portal page records audio in the browser (MediaRecorder) and uploads it to the PC for transcription.
  Microphone access in a phone browser needs a secure context; the portal is HTTPS, but a self-signed certificate may
  block the mic on some phones. If so, the mic button explains why and the rest of the chat works.

### History ("caching conversations")

- One JSON file per conversation in `%APPDATA%\Maison\chats\` (respects `MAISON_CONFIG_DIR`), with attachments stored
  beside it. Kept until the user deletes them.
- The title is generated from the first message (a short model call after the first reply, or the first words as a
  fallback).
- Search matches titles and message text.
- The PC app and the phone see the same list; a chat open in both places shows the same messages.

### Water nudge (owner asked for this)

- maison counts **AI replies** in the chat. Each reply counts as **2 mL** of data-centre cooling water that a cloud AI
  would have used and a home PC doesn't.
- Side-panel footer shows the running total, e.g. "💧 1.4 L of data-centre water not used", with an ⓘ that explains:
  estimate of on-site cooling water only, published estimates range from 0.26 mL (Google, 2025) to 2.2 mL (UC Riverside,
  2023) per reply, and that electricity also uses water, so this is "not used by a data centre", not a net saving.
- Each time the total passes another 250 mL (a glass, about every 125 replies), a friendly one-line nudge appears under
  the reply, e.g. "💧 That's a glass of water a data centre didn't drink. Maybe go have one yourself!" Dismissable, at
  most once per glass, never interrupts typing.
- The counter is per PC, stored with the chat data, and survives deleting chats.

### Speed check (from the earlier ideas list)

- A speed test already exists for the main model on the Dashboard (`Speed_Click` → `OllamaClient.SpeedTestAsync`). Extend
  it to the **Models** page: a "Test speed" action per installed model showing tokens/second on this PC, so people can
  compare models. Small, independent of the chat.

## Portal changes (technical notes for the builder)

- New authenticated endpoints for the chat (list/get/rename/delete conversations, send a message with streaming reply,
  upload an attachment, upload audio for transcription). Same `Authed` + `SameOrigin` + `X-Maison` checks as existing
  change endpoints.
- `Kestrel MaxRequestBodySize` is 64 KB today; attachment and audio uploads need a larger per-endpoint limit (builder's
  call, stated in the UI).
- CSP today: `img-src 'self' data:`, `connect-src 'self' wss:`. Image previews may need `blob:`; the mic needs nothing
  extra. Keep it as tight as possible.
- Streaming to the phone: WebSocket or Server-Sent Events, builder's choice.

## Tests

- Self-test (`build.ps1 -Test`) gains a chat check: open the chat page, send a message to the selected model (or a
  stubbed reply if no model is installed), confirm a reply renders and a conversation file is written, screenshot the
  simple view (sidebar closed and open) and the Advanced Chat page.
- A portal self-test path (existing `--portal`) checks the chat endpoints refuse unauthenticated and cross-origin requests.

## Left to the builder

- File/class layout (e.g. a `Services/Chat` folder), storage format details, streaming transport.
- Exact system prompt, title generation, document fitting rule, size limits, starter-card prompts.
- Markdown rendering library for the page (bundled, permissive licence, no CDN).
- How the chat page is hosted inside the app (`NavigateToString` like terminals, or a virtual host mapping) and how it
  talks to C# (WebView2 messages in the app, HTTP/WebSocket on the portal). One page should work in both.

## Decisions from the builder check (owner, 2026-11-16)

1. **Privacy wording follows reality.** The status pill and footer are computed from live state, never hard-coded:
   - Local AI: pill "● Ready · private · on your PC", footer "Nothing you type leaves this PC".
   - AI pool on: pill names where the AI runs (e.g. "● Ready · on Gaming-PC, at home", using the pool's PC names as the
     Dashboard does via `PoolWhere`), footer "Nothing you type leaves your home".
   - Web links: fetched automatically and always shown as a chip ("📄 Read: example.com/…"). A new Settings switch
     **"Read links I paste"** (default on) turns this off; when off, links are passed to the model as plain text.
   - Portal open to the internet is the user's own setting and is already encrypted; no extra wording in the chat.
   - The README must describe these cases accurately.
2. **Replies belong to the PC, not the page (live).** C# owns each conversation and each in-progress reply, like
   `TerminalHub` owns terminal sessions. A reply keeps generating if the page that asked goes away (phone locks,
   switching Simple ↔ Advanced). Every open viewer of that conversation (app WebView2, phone portal) sees it stream live.
   While a reply is generating, sending from any viewer is disabled for that conversation (Stop works from any viewer).
3. **Long chats are trimmed visibly.**
   - An attachment's content (image, document text, fetched page) is sent to the model only on the turn it was attached.
     Later turns carry a one-line placeholder (e.g. "[earlier: lease-renewal.pdf, 12 pages]"), unless the user's new
     message refers to that file again (by name, or by replying about "the document/photo" — builder's rule), in which
     case it is re-sent if it fits.
   - Before each request maison fits the conversation to the context window itself (newest first, leaving room for the
     reply), so Ollama never truncates silently. When older messages are left out, the chat shows a gentle inline note
     once: "I can't remember the start of this chat anymore. Start a new chat for a fresh topic." The chat keeps working.
   - Per message, store extracted text and a token estimate so fitting can be redone each turn.

## Calls Claude made (for the owner to check while reading)

- Separate "Chat text size" setting instead of reusing the terminal font size.
- Chat uses the Dashboard's main model and its context variant; no model picker in the simple view.
- `keep_alive` 30 minutes; each conversation pinned to one pool PC via its own relay session.
- Links fetched automatically (no model tool-calling).
- Whisper "base"-class multilingual model (~150 MB), downloaded on first mic tap.
- Water: 2 mL per reply, nudge every 250 mL, counter survives deleting chats.
- Phone portal lands on the chat; the old dashboard page stays reachable from the side panel.
- The `"chat"` launch kind (`ollama run`) is removed everywhere, including Settings → Start commands → Chat.
