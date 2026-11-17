# maison Chat Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A friendly, private chat built into maison that becomes the simple view's main screen, appears as a Chat page in Advanced, and is the phone portal's landing page.

**Architecture:** One HTML/JS chat page (embedded in the exe) is shown in WebView2 in the app and served by the portal to phones. Both talk the same JSON message protocol to a C# `ChatHub`. The hub owns conversations and in-progress replies, like `TerminalHub` owns terminals. It streams Ollama `/api/chat` replies to every open viewer and persists each conversation as JSON in `%APPDATA%\Maison\chats`. Pure logic (storage, context fitting, water, documents, protocol) lives in `src/Services/Chat/` with no WPF dependency and is unit-tested.

**Tech Stack:** C# / .NET 10, WPF + WPF-UI 4.3, WebView2, ASP.NET Core Kestrel (portal), xUnit (new), UglyToad.PdfPig, DocumentFormat.OpenXml, Whisper.net (+ Whisper.net.Runtime), marked + DOMPurify (bundled JS).

**Spec:** `docs/superpowers/specs/2026-11-16-maison-chat-design.md`

## Global Constraints

- maison stays one self-contained exe built by `.\build.ps1`. No Python, Docker or CDN. JS libraries are bundled as embedded resources.
- The Whisper speech model is not in the exe. It downloads on first mic use into `%LOCALAPPDATA%\Maison\whisper\ggml-base.bin` (multilingual base, about 148 MB), with progress.
- New libraries need permissive licences and an entry in `THIRD-PARTY-NOTICES.md`. Pin exact package versions in csproj files.
- Chat data folder: `Path.Combine(AppConfig.Folder, "chats")`. This respects `MAISON_CONFIG_DIR`. One `<id>.json` per conversation, plus `<id>/` for attachment files and `water.json`.
- Chat model = the Dashboard's plan: `IShell.ChatPlanAsync()` returns `Launcher.Plan` (`Main` is already the context variant from `Launcher.EffectiveModel`, `Ctx` is the window). Ollama `keep_alive` is `"30m"`.
- Water: **2 mL per AI reply**, a nudge each time the total crosses another **250 mL**. Exact copy:
  - Sidebar total: `💧 {L:0.0} L of data-centre water not used` (below 1 L: `💧 {mL} mL of data-centre water not used`)
  - Nudge: `💧 That's a glass of water a data centre didn't drink. Maybe go have one yourself!`
  - ⓘ text: `An estimate of the cooling water a cloud AI's data centre would have used for these replies: published figures range from 0.26 mL (Google, 2025) to 2.2 mL (UC Riverside, 2023) per reply; maison counts 2 mL. Electricity uses water too, so this is water a data centre didn't use, not a net saving.`
- Status copy (computed, never hard-coded in the page):
  - Local: pill `Ready · private · on your PC`, footer `Nothing you type leaves this PC`
  - Pool: pill `Ready · on {where}, at home` (`where` = what the Dashboard shows via `PoolWhere()`), footer `Nothing you type leaves your home`
  - Not ready: pill `AI isn't running`, footer unchanged, and the input is disabled with the line `The AI engine isn't running. Open Advanced → Dashboard and press Start.`
- Trim note copy: `I can't remember the start of this chat anymore. Start a new chat for a fresh topic.`
- Empty-state greeting `Hi! What can I help with?`. Starter cards: ✍️ Write something / an email, a card, a post · 📄 Explain a document / drop in a PDF or letter · 📷 Look at a photo / or a screenshot · 💡 Help me decide / talk it through.
- Limits (state them in the UI when hit): at most 5 files per message, 20 MB per file. Images are downscaled so the longest side is ≤ 1568 px before sending. Each chat WebSocket message is capped at 30 MB.
- Keep the repo rules in `AGENTS.md`. Don't reformat untouched code. Use `__` for underscores in XAML text. Overlays over WebView2 must be their own windows.
- The portal keeps `Authed` + `SameOrigin` on every chat request, as for terminals.
- **Tests:** this plan adds the repo's first unit-test project, `tests/Maison.Tests` (xUnit), for the pure logic. The app self-test (`.\build.ps1 -Test`, plus flags) stays the integration test. Run unit tests with `dotnet test tests\Maison.Tests`.

## Review Focus

1. **Bad documents:** a scanned PDF (no text), a password-protected PDF, a corrupt .docx, or an unknown file type. Each should give a clear chat note naming the file, not crash or hang. Tested in Task 4.
2. **AI goes away mid-reply:** Ollama stops, or a pool PC disappears. The partial reply is kept and marked, the chat shows `Something went wrong: {reason}. Your message is saved; press ↻ to try again.`, and the conversation is usable again. Tested in Task 6.
3. **Two viewers at once:** the phone sends while the PC is streaming. The send is refused with `Still answering… wait or press Stop.`, and Stop from either viewer stops the reply. Tested in Task 6.
4. **Huge screenshot:** a 4K/8 MB PNG pasted. It's downscaled to ≤ 1568 px and stays under the limits, and the thumbnail still shows. Tested in Task 4.
5. **Damaged history:** a corrupt or half-written `<id>.json` (app killed mid-save). The list skips it, the other chats load, and saves are atomic (write tmp, then move). Tested in Task 1.

---

## File Structure

| File | Responsibility |
|---|---|
| `tests/Maison.Tests/Maison.Tests.csproj` | xUnit project referencing `src/Maison.csproj` |
| `src/Services/Chat/ChatModels.cs` | `Conversation`, `ChatMessage`, `ChatAttachment`, `ConversationSummary` |
| `src/Services/Chat/ChatStore.cs` | Load/save/list/search/rename/delete conversations and attachment files |
| `src/Services/Chat/WaterMeter.cs` | Reply counter → mL, glass crossings, persisted `water.json` |
| `src/Services/Chat/ContextFitter.cs` | Token estimates; which messages/attachments go to the model; trim flags |
| `src/Services/Chat/DocumentReader.cs` | PDF/DOCX/text extraction, image downscale, file-type routing |
| `src/Services/WebText.cs` | Shared URL fetch + `HtmlToText` (moved out of `ReaderMcp`) + `FindLinks` |
| `src/Services/Chat/IChatBackend.cs` | Backend interface + `OllamaChatBackend` (streaming `/api/chat`, title call) |
| `src/Services/Chat/ChatHub.cs` | Live conversations, send/stop/busy, broadcast to viewers, notes, water, pool route |
| `src/Services/Chat/ChatLink.cs` | One viewer's protocol endpoint: parses page messages, sends hub events as JSON |
| `src/Services/Chat/ChatStatus.cs` | Pill/footer/theme computation |
| `src/Services/Chat/Speech.cs` | Whisper model download + WAV transcription |
| `src/Assets/chat/chat.html`, `chat.css`, `chat.js` | The chat page (both app and portal) |
| `src/Assets/chat/vendor/marked.min.js`, `purify.min.js` | Markdown + sanitising (bundled) |
| `src/Services/Chat/ChatPage.cs` | Builds the page HTML with inlined assets for `"webview"` or `"ws"` mode |
| `src/Controls/ChatViewer.cs` | WebView2 host for the chat page (like `TerminalViewer`) |
| `src/Views/ChatView.xaml(.cs)` | Advanced "Chat" page |
| Modified: `SimpleView.xaml(.cs)`, `MainWindow.xaml(.cs)`, `IShell.cs`, `SettingsView.xaml(.cs)`, `Models.cs`, `WebPortal.cs`, `PortalSelfTest.cs`, `ReaderMcp.cs`, `OllamaClient.cs`, `ModelsView.xaml(.cs)`, `Launcher.cs`, `TerminalsView.xaml.cs`, `PoolView.xaml.cs`, `PoolHost.cs`, `Assets/portal/index.html`, `Maison.csproj`, docs | as per tasks |

Start on a new branch from the current one: `git switch -c maison-chat`.

---

### Task 1: Test project, chat models and ChatStore

**Files:**
- Create: `tests/Maison.Tests/Maison.Tests.csproj`, `tests/Maison.Tests/ChatStoreTests.cs`
- Create: `src/Services/Chat/ChatModels.cs`, `src/Services/Chat/ChatStore.cs`

**Interfaces:**
- Produces:
  - `sealed class ChatAttachment { string Id; string Name; string Kind /* "image"|"document"|"link" */; string? File /* stored filename under <convId>/ */; string? Text; int Pages; int Tokens; string? Note; string? Url; }`
  - `sealed class ChatMessage { string Id; string Role /* "user"|"assistant"|"note" */; string Text; string? Thinking; List<ChatAttachment> Attachments; int Tokens; DateTime Created; bool Stopped; string? Error; }`
  - `sealed class Conversation { string Id; string Title; DateTime Created; DateTime Updated; List<ChatMessage> Messages; bool TrimNoted; }`
  - `sealed record ConversationSummary(string Id, string Title, DateTime Updated);`
  - `sealed class ChatStore(string root)` with `IReadOnlyList<ConversationSummary> List(string? query = null)` (newest first; the query matches title or any message text, case-insensitive), `Conversation? Load(string id)`, `void Save(Conversation c)` (atomic: tmp + move), `void Rename(string id, string title)`, `void Delete(string id)` (json + attachment folder), `string SaveAttachment(string convId, string name, byte[] data)` (returns the stored filename), `byte[]? ReadAttachment(string convId, string file)`, `Conversation Create()` (new id = 12 hex chars, title `New chat`).
  - `static string ChatStore.DefaultRoot => Path.Combine(AppConfig.Folder, "chats")`

- [ ] **Step 1: Create the test project.** `Maison.Tests.csproj`: `net10.0-windows`, `<UseWPF>true</UseWPF>`, `<RuntimeIdentifier>win-x64</RuntimeIdentifier>`, `<ValidateExecutableReferencesMatchSelfContained>false</ValidateExecutableReferencesMatchSelfContained>`, packages `Microsoft.NET.Test.Sdk`, `xunit`, `xunit.runner.visualstudio` (pin current stable versions), and `<ProjectReference Include="..\..\src\Maison.csproj" />`. Each test class uses a fresh temp folder (`Path.Combine(Path.GetTempPath(), "maison-tests", Guid.NewGuid().ToString("N"))`) and deletes it in `Dispose`.

- [ ] **Step 2: Write the failing tests** in `ChatStoreTests.cs`:
  - `Save_then_Load_round_trips_messages_and_attachments`: save a conversation with 2 messages, one with an image attachment. `Load` returns equal `Title`, `Messages.Count == 2`, and `Attachments[0].Kind == "image"`.
  - `List_is_newest_first_and_search_matches_title_and_text`: three convs with `Updated` t1<t2<t3, then `List()` gives ids `[c3,c2,c1]`. `List("lease")` returns only the conv whose message text contains "Lease".
  - `Corrupt_file_is_skipped_by_List_and_Load_returns_null`: write `bad.json` with `{"Id":` and save one good conv. `List().Count == 1` and `Load("bad") == null`.
  - `Delete_removes_json_and_attachment_folder`: after `SaveAttachment(c.Id,"a.png",bytes)` and `Delete(c.Id)`, neither `<id>.json` nor `<id>/` exists.
  - `Save_is_atomic_no_tmp_left_behind`: after `Save`, there are no `*.tmp` files in the root.
  - `SaveAttachment_sanitises_name`: `SaveAttachment(id, "..\\..\\evil.txt", b)` returns a name with no path separators, and the file is inside `<root>/<id>/`.

- [ ] **Step 3: Run and confirm they fail.** Run: `dotnet test tests\Maison.Tests --filter FullyQualifiedName~ChatStoreTests`. Expected: build errors, because the types don't exist yet.

- [ ] **Step 4: Implement `ChatModels.cs` and `ChatStore.cs`.** Use System.Text.Json with `JsonSerializerDefaults.Web`. Stored attachment names are `{8 hex}-{Path.GetFileName(name) with invalid chars replaced by '_'}`.

- [ ] **Step 5: Run the tests.** Same command. Expected: 6 passed.

- [ ] **Step 6: Commit** — `git add tests src/Services/Chat && git commit -m "Chat: test project, conversation models and store"`

---

### Task 2: WaterMeter

**Files:** Create `src/Services/Chat/WaterMeter.cs`, `tests/Maison.Tests/WaterMeterTests.cs`

**Interfaces:**
- Produces: `sealed class WaterMeter(string file)` with `const double MlPerReply = 2.0`, `const double GlassMl = 250.0`, `long Replies { get; }`, `double Millilitres => Replies * MlPerReply`, `bool AddReply()` (adds one reply, saves, and returns true when this reply pushed the total across a new 250 mL multiple), `string TotalText()` (exact copy from Global Constraints), `const string NudgeText`, `const string InfoText`.

- [ ] **Step 1: Write the failing tests:**
  - `AddReply_crosses_a_glass_every_125_replies`: 124 calls return false, the 125th returns true, the 126th to 249th return false, the 250th returns true.
  - `TotalText_formats_mL_then_litres`: at 3 replies, `"💧 6 mL of data-centre water not used"`; at 700 replies, `"💧 1.4 L of data-centre water not used"`.
  - `Persists_across_instances`: 10 replies, then a new `WaterMeter(sameFile).Replies == 10`.
  - `Missing_or_corrupt_file_starts_at_zero`.
- [ ] **Step 2: Run** `dotnet test tests\Maison.Tests --filter FullyQualifiedName~WaterMeterTests`. Expected: FAIL (the type doesn't exist).
- [ ] **Step 3: Implement.** Store the file as `{"replies": n}`, saved with tmp + move. Use invariant culture with one decimal for litres.
- [ ] **Step 4: Run.** Expected: 4 passed.
- [ ] **Step 5: Commit** — `"Chat: water meter"`

---

### Task 3: ContextFitter

**Files:** Create `src/Services/Chat/ContextFitter.cs`, `tests/Maison.Tests/ContextFitterTests.cs`

**Interfaces:**
- Consumes: `Conversation`, `ChatMessage`, `ChatAttachment` (Task 1).
- Produces:
  - `static int ContextFitter.Estimate(string text)` = `(int)Math.Ceiling(text.Length / 3.5)`. `const int ImageTokens = 1000`.
  - `sealed record FitResult(IReadOnlyList<FitMessage> Messages, bool OlderDropped, IReadOnlyList<string> Notes);`
  - `sealed record FitMessage(string Role, string Content, IReadOnlyList<string> ImageFiles /* attachment File names */);`
  - `static FitResult ContextFitter.Fit(Conversation c, string systemPrompt, int contextTokens)`. The last message in `c.Messages` is the new user message. Messages with role `"note"` are never sent.

The algorithm isn't determined by the tests alone, so here it is:
```
reserve = clamp(contextTokens / 4, 1024, 8192); budget = contextTokens - reserve - Estimate(systemPrompt)
newest = last user message
for each attachment A on an earlier message:
    referred = newest.Text contains A.Name (case-insensitive, also without extension)
               OR (newest.Text contains a kind word for A.Kind  // image: photo|picture|image|screenshot ;
                                                                // document: document|pdf|file|letter|page ;
                                                                // link: link|article|page|site
                   AND A is the most recent attachment of that Kind)
    rendered = referred ? full content : "[earlier: {A.Name}" + (A.Pages>0 ? $", {A.Pages} pages" : "") + "]"
newest renders with full attachment content; document/link text goes in the content as
    "\n\n--- {A.Name} ---\n{A.Text}\n--- end of {A.Name} ---"
if newest alone > budget: cut its longest document text to fit, and add the note
    "Only the first {k} of {n} pages of {A.Name} fit. Ask about a specific part to focus on it."
    (use characters instead of pages when Pages == 0: "Only the first {p}% of {A.Name} fit. …")
walk backwards from the message before newest, adding whole messages while the total ≤ budget;
the first one that doesn't fit stops the walk → OlderDropped = true
images count ImageTokens each; an older image that is only a placeholder costs nothing
```

- [ ] **Step 1: Write the failing tests:**
  - `Short_chat_sends_everything_in_order`: 4 small messages, ctx 32768, giving 4 FitMessages in the same order with `OlderDropped == false`.
  - `Notes_are_never_sent`.
  - `Old_attachment_becomes_placeholder`: msg1 has `lease.pdf` (Pages 12, Text 5000 chars), and the new message says "thanks!". The msg1 content contains `"[earlier: lease.pdf, 12 pages]"` and not the document text.
  - `Old_attachment_resent_when_named` (new text "what does lease.pdf say about pets") and `…_when_kind_word_used` ("in the document, what's the notice period?"). Both contain the document text.
  - `Long_chat_drops_oldest_and_flags`: 200 messages of 2000 chars each, ctx 32768, so `OlderDropped == true`, the last FitMessage is the newest, and the total estimate is ≤ budget.
  - `Oversized_new_document_is_cut_with_note`: newest has a doc of 400 000 chars and Pages 120, ctx 32768. Notes has one entry matching `^Only the first \d+ of 120 pages of .+ fit\.`.
  - `Images_only_on_newest_or_referred`: msg1 image, newest "hi". msg1's FitMessage `ImageFiles` is empty and newest's lists its own images.
- [ ] **Step 2: Run** `--filter FullyQualifiedName~ContextFitterTests`. Expected: FAIL.
- [ ] **Step 3: Implement** per the algorithm. Pages per char for cutting: `perPage = Text.Length / Pages`, `k = floor(keptChars / perPage)`.
- [ ] **Step 4: Run.** Expected: 8 passed.
- [ ] **Step 5: Commit** — `"Chat: context fitting with visible trimming"`

---

### Task 4: Documents, images and links

**Files:**
- Create `src/Services/Chat/DocumentReader.cs`, `src/Services/WebText.cs`, `tests/Maison.Tests/DocumentReaderTests.cs`, `tests/Maison.Tests/WebTextTests.cs`
- Modify `src/Services/ReaderMcp.cs` (use `WebText`), `src/Maison.csproj` (packages)

**Interfaces:**
- Produces:
  - `sealed record ReadResult(string Kind /* "image"|"document" */, string? Text, int Pages, byte[]? ImageBytes /* PNG/JPEG after downscale */, string? Problem /* user-facing, names the file */);`
  - `static ReadResult DocumentReader.Read(string name, byte[] data)`. It routes on the extension and magic bytes: images (png, jpg/jpeg, webp, gif first frame) are downscaled to a longest side ≤ 1568 px and re-encoded (JPEG q90, or PNG if the source has alpha) with WPF `BitmapDecoder`/`TransformedBitmap`. `.pdf` uses PdfPig. `.docx` uses OpenXml (paragraph text, tables as tab-separated rows). Text-like extensions (`.txt .md .csv .json .xml .html .log .cs .py .js .ts .ps1 .yml .yaml .ini`) are read as UTF-8 with BOM detection.
  - Problems, exact copy: scan → `"{name} is a scanned PDF with no text in it. Try a screenshot of the page instead."`; encrypted → `"{name} is password-protected, so I can't read it."`; corrupt → `"I couldn't open {name}. It may be damaged."`; unknown type → `"I can't read {name} files yet. Try a PDF, Word document, text file or picture."`; > 20 MB → `"{name} is bigger than 20 MB, which is too big to attach."`
  - `static class WebText`: `Task<string> FetchTextAsync(Uri url, CancellationToken ct)` (what ReaderMcp did: GitHub raw rewrite, 5 MB cap, non-text types throw `InvalidOperationException` with the same messages), `string HtmlToText(string html)` (moved verbatim), `IReadOnlyList<Uri> FindLinks(string text)` (http/https only, trailing `.,;:!?)]'"` trimmed, de-duplicated, max 3).
- [ ] **Step 1: Add packages** to `src/Maison.csproj`: `UglyToad.PdfPig` and `DocumentFormat.OpenXml` (pin current stable).
- [ ] **Step 2: Write the failing tests.** Build fixtures in-test: a PDF with PdfPig's `PdfDocumentBuilder` (2 pages of text), an image-only PDF (one page, no text), a docx via OpenXml (`WordprocessingDocument.Create`, 2 paragraphs + a 2×2 table), and a 4000×3000 PNG via `WriteableBitmap` → `PngBitmapEncoder`. Tests run on an STA thread for the WPF imaging calls (helper `Sta.Run(Action)`).
  - `Pdf_text_and_page_count`: Kind "document", Pages 2, Text contains both pages' strings.
  - `Scanned_pdf_reports_problem`: Problem equals the exact scan copy.
  - `Corrupt_pdf_and_docx_report_problem`: random bytes named `x.pdf` / `x.docx` give the corrupt copy, with no exception.
  - `Docx_paragraphs_and_table`: Text contains both paragraphs and `"a\tb"`.
  - `Big_png_is_downscaled`: Kind "image", decoded width 1568 and height 1176.
  - `Unknown_extension_problem` (`x.exe`) and `Over_20MB_problem`.
  - `WebTextTests.FindLinks_trims_punctuation_and_caps_at_3`: `"see https://a.com/x). and http://b.org, https://a.com/x"` gives `[https://a.com/x, http://b.org/]`.
  - `WebTextTests.HtmlToText_keeps_headings_and_links`: `<h2>Hi</h2><a href="https://x">y</a>` contains `"## Hi"` and `"[y](https://x)"`.
- [ ] **Step 3: Run** `--filter "FullyQualifiedName~DocumentReaderTests|FullyQualifiedName~WebTextTests"`. Expected: FAIL.
- [ ] **Step 4: Implement** `DocumentReader` and `WebText`. Change `ReaderMcp.ReadUrlAsync` and `ReaderMcp.HtmlToText` callers to use `WebText` (keep `ReaderMcp.HtmlToText` as a one-line forwarder if anything else references it).
- [ ] **Step 5: Run** the tests plus `dotnet build src -c Release`. Expected: all pass, and the build succeeds with 0 errors.
- [ ] **Step 6: Commit** — `"Chat: read PDFs, Word files, images and links"`

---

### Task 5: Ollama chat backend

**Files:** Create `src/Services/Chat/IChatBackend.cs`, `tests/Maison.Tests/OllamaChatBackendTests.cs`. Modify `src/Services/OllamaClient.cs`.

**Interfaces:**
- Produces:
  - `sealed record BackendMessage(string Role, string Content, IReadOnlyList<byte[]> Images);`
  - `abstract record StreamEvent; sealed record ContentDelta(string Text) : StreamEvent; sealed record ThinkingDelta(string Text) : StreamEvent; sealed record StreamDone(int PromptTokens, int ReplyTokens) : StreamEvent;`
  - `interface IChatBackend { IAsyncEnumerable<StreamEvent> StreamAsync(string baseUrl, string model, IReadOnlyList<BackendMessage> messages, CancellationToken ct); Task<string> CompleteAsync(string baseUrl, string model, string prompt, CancellationToken ct); }`
  - `sealed class OllamaChatBackend : IChatBackend`. It POSTs `/api/chat` with `{model, messages:[{role, content, images:[base64…]}], stream:true, keep_alive:"30m"}` and reads NDJSON lines: `message.content` → ContentDelta, `message.thinking` → ThinkingDelta, `done:true` → StreamDone(`prompt_eval_count`, `eval_count`). An `error` field throws `InvalidOperationException(error)`. `CompleteAsync` posts `stream:false, think:false`.
  - `internal static IEnumerable<StreamEvent> OllamaChatBackend.ParseLine(string json)` (parsing kept testable).
  - `static Task<bool> OllamaClient.HasVisionAsync(string model)`: true when `/api/show` `capabilities` contains `"vision"`. Cached per model. Network errors give true (let Ollama decide).
- [ ] **Step 1: Write the failing tests** for `ParseLine`: a content chunk, a thinking chunk, a done chunk with counts 12/34, a line with `"error":"model not found"` (throws with that message), and a blank line (yields nothing).
- [ ] **Step 2: Run** `--filter FullyQualifiedName~OllamaChatBackendTests`. Expected: FAIL.
- [ ] **Step 3: Implement** `IChatBackend.cs` and `HasVisionAsync`. Use a `HttpClient` per base URL with an infinite timeout. Cancellation disposes the response stream.
- [ ] **Step 4: Run.** Expected: 5 passed.
- [ ] **Step 5: Commit** — `"Chat: streaming Ollama backend"`

---

### Task 6: ChatHub (live conversations)

**Files:** Create `src/Services/Chat/ChatHub.cs`, `tests/Maison.Tests/ChatHubTests.cs` (with a `FakeBackend : IChatBackend` that yields scripted events, can block on a `TaskCompletionSource`, or can throw).

**Interfaces:**
- Consumes: `ChatStore`, `WaterMeter`, `ContextFitter`, `DocumentReader`, `WebText`, `IChatBackend`.
- Produces:
  - `sealed record ChatEnvironment(Func<Task<(string BaseUrl, string Model, int Ctx)?>> Model, Func<string, Task<bool>> HasVision, Func<bool> ReadLinks, Func<string, string> PoolUrlFor /* convId → base URL; identity of BaseUrl when not pooled */);`
  - `sealed class ChatHub(ChatStore store, WaterMeter water, IChatBackend backend, ChatEnvironment env)`
  - `event Action<HubEvent>? Event;` where HubEvent is one of: `ListChanged`, `ConversationChanged(string Id)`, `Delta(string ConvId, string MsgId, string? Text, string? Thinking)`, `Busy(string ConvId, bool On)`, `Note(string ConvId, string Text, string Kind /* "trim"|"doc"|"water"|"error"|"info" */)`, `Water(string TotalText)`.
  - `string SystemPrompt { get; }` (builder writes it: friendly, plain language, ask when unsure, say when you don't know, answer in the user's language)
  - `bool IsBusy(string convId)`
  - `Task<SendResult> SendAsync(string convId, string text, IReadOnlyList<(string Name, byte[] Data)> files)`. It returns immediately after the user message is saved and generation has started in the background. `SendResult` is `Ok`, or `Refused(string reason)` with exact reasons: busy → `Still answering… wait or press Stop.`; > 5 files → `You can attach up to 5 files at a time.`; model not ready → `The AI engine isn't running. Open Advanced → Dashboard and press Start.`; image on a non-vision model → `{model} can't look at pictures. Pick a model with vision in Advanced → Models.`
  - `void Stop(string convId)`; `Task RetryAsync(string convId)` (re-runs generation for the last user message after an error)
  - `Conversation New()`, `Conversation? Get(string id)`, `IReadOnlyList<ConversationSummary> List(string? q)`, `void Rename(string id, string title)`, `void Delete(string id)` (refused while busy), `string WaterText`
- Behaviour to pin in tests:
  - One generation per conversation at a time. Generation runs on a background task and does not depend on any viewer.
  - Per reply, throttle `Delta` events to at most one every 50 ms per conversation (always flush the last).
  - Links: when `env.ReadLinks()` is true, each link found by `WebText.FindLinks` is fetched (10 s timeout) into a `"link"` attachment on the user message. A failed fetch adds a `Note(..., "info")` `Couldn't read {host}: {reason}` and continues.
  - Before calling the backend: `ContextFitter.Fit`. If `OlderDropped && !conv.TrimNoted`, add a `"note"` message with the trim copy, set `TrimNoted`, and raise `Note(…,"trim")`. Fit notes become `Note(…,"doc")` and are also saved as note messages.
  - Stop or app exit marks the assistant message `Stopped = true` and keeps its text. A backend exception sets `Error` and raises `Note(id, "Something went wrong: {reason}. Your message is saved; press ↻ to try again.", "error")`.
  - On a completed reply: `water.AddReply()`, then raise `Water(TotalText)`. If it crossed a glass, raise `Note(id, WaterMeter.NudgeText, "water")` (not saved as a message).
  - Title: after the first completed reply, call `backend.CompleteAsync(…, "Write a short title (3 to 6 words, no quotes) for a chat that starts with: {first user text, max 300 chars}")`. Trim it, take the first line, max 60 chars. On failure, or an empty result, use the first 6 words of the first user message. Then raise `ListChanged`.
- [ ] **Step 1: Write the failing tests:**
  - `Send_streams_saves_and_counts_water`: FakeBackend yields "Hel","lo", Done. After completion, the stored conv has an assistant message "Hello", Delta events concatenate to "Hello", and `water.Replies == 1`.
  - `Second_send_while_busy_is_refused_with_copy`.
  - `Stop_keeps_partial_text_and_marks_stopped`.
  - `Backend_error_keeps_user_message_and_raises_error_note`, then `RetryAsync` succeeds.
  - `Generation_continues_with_no_subscribers` (no Event handlers attached, and the reply still completes and is saved).
  - `Trim_note_added_once`: ctx 4096 and many long messages give exactly one note message with the trim copy across two sends.
  - `Glass_nudge_raised_on_crossing` (water preset to 124 replies).
  - `Image_on_non_vision_model_refused_with_copy`.
  - `Title_generated_after_first_reply_with_fallback` (Complete throws, so the title is the first 6 words).
  - `Delete_while_busy_refused`.
- [ ] **Step 2: Run** `--filter FullyQualifiedName~ChatHubTests`. Expected: FAIL.
- [ ] **Step 3: Implement `ChatHub`.** Saving: after the user message, on `StreamDone`/stop/error, and at most every 2 s during streaming.
- [ ] **Step 4: Run.** Expected: 10 passed.
- [ ] **Step 5: Commit** — `"Chat: live conversation hub"`

---

### Task 7: Protocol (ChatLink) and status

**Files:** Create `src/Services/Chat/ChatLink.cs`, `src/Services/Chat/ChatStatus.cs`, `tests/Maison.Tests/ChatLinkTests.cs`

**Interfaces:**
- Consumes: `ChatHub` (Task 6), `Speech` (Task 9, via the `transcribe` delegate below, so this task doesn't depend on it).
- Produces the wire protocol (JSON objects with field `t`), shared by WebView2 and the portal WebSocket:
  - Page → host: `hello` · `list {q?}` · `open {id}` · `new` · `send {id, text, files:[{name, data(base64)}]}` · `stop {id}` · `retry {id}` · `rename {id, title}` · `delete {id}` · `voice {wav(base64)}` · `sidebar {open}` · `file {id, file}` (asks for an attachment's bytes for thumbnails)
  - Host → page: `theme {accent, textSize /* "small"|"normal"|"large" */}` · `status {pill, footer, ready, warning?}` · `list {items:[{id,title,updated}]}` · `conv {conv, busy}` · `delta {id,msgId,text?,thinking?}` · `busy {id,on}` · `note {id,text,kind}` · `water {text, info}` · `refused {id?, text}` · `voice {state /* "downloading"|"ready"|"text"|"error" */, progress?, text?}` · `file {id, file, mime, data}` · `sidebar {open}`
  - `sealed class ChatLink : IDisposable` — `ChatLink(ChatHub hub, Action<string> send, Func<ChatStatusInfo> status, Func<byte[], IProgress<double>, Task<string>>? transcribe, Func<bool> getSidebar, Action<bool> setSidebar)`. `void Receive(string json)` dispatches. On `hello` it sends `theme`, `status`, `list`, `water`, and `sidebar`. The link subscribes to `hub.Event` and forwards only events for the conversation it has open, plus list/water. Also `void PushTheme()` and `void PushStatus()`.
  - `sealed record ChatStatusInfo(string Pill, string Footer, bool Ready, string? Warning);`
  - `static ChatStatusInfo ChatStatus.Describe(bool ready, bool pool, string poolWhere, string? warning)` (exact copy from Global Constraints).
- [ ] **Step 1: Write the failing tests** (fake hub backend from Task 6):
  - `Hello_sends_theme_status_list_water_sidebar_in_order`
  - `Open_then_send_streams_delta_only_for_open_conv`: two links, one opened on A and one on B. Sending in A sends delta to link A only, but `list` goes to both.
  - `Malformed_json_is_ignored`
  - `Status_copy_local_pool_and_not_ready`: three `Describe` cases equal the exact strings.
  - `Send_refusal_becomes_refused_message`.
- [ ] **Step 2: Run** `--filter FullyQualifiedName~ChatLinkTests`. Expected: FAIL.
- [ ] **Step 3: Implement.** Serialise with `JsonSerializerDefaults.Web`. Decode base64 files with a total cap of 5 × 20 MB.
- [ ] **Step 4: Run.** Expected: 5 passed.
- [ ] **Step 5: Commit** — `"Chat: page protocol and status copy"`

---

### Task 8: The chat page and the in-app viewer

**Files:**
- Create `src/Assets/chat/chat.html`, `chat.css`, `chat.js`, `src/Assets/chat/vendor/marked.min.js`, `src/Assets/chat/vendor/purify.min.js`, `src/Services/Chat/ChatPage.cs`, `src/Controls/ChatViewer.cs`
- Modify `src/Maison.csproj` (`<EmbeddedResource Include="Assets\chat\**\*.*" LogicalName="chat/%(RecursiveDir)%(Filename)%(Extension)" />`; check the slash in RecursiveDir matches the lookup), `src/MainWindow.xaml.cs` (self-test `--chat`), `THIRD-PARTY-NOTICES.md`

**Interfaces:**
- Consumes: `ChatLink` (Task 7).
- Produces:
  - `static string ChatPage.Build(string mode /* "webview"|"ws" */)`: inlines css + vendor js + chat.js into chat.html. In `"webview"` mode the bridge uses `window.chrome.webview.postMessage(obj)` / `addEventListener('message')`. In `"ws"` mode it uses a WebSocket to `/ws/chat` with reconnect (1 s, 2 s, 5 s), and a `PC & sessions` item in the side panel links to `/pc`.
  - `sealed class ChatViewer : Grid, IDisposable` — `ChatViewer(Func<ChatLink> makeLink)`, `Task StartAsync()` (reuses the WebView2 environment folder that `TerminalViewer` uses), `void PushTheme()`, `void PushStatus()`, `Task CaptureAsync(string file)`, `Task<string> EvalAsync(string js)`.
  - A static app-wide `ChatHub` instance: `ChatHub App.Chat` (or `ChatService.Hub`), created at startup with `ChatStore.DefaultRoot`, `WaterMeter(Path.Combine(ChatStore.DefaultRoot, "water.json"))`, `OllamaChatBackend`, and an environment wired in Task 10.
- Page behaviour (layout from the spec's "What the user sees"; mockup `chat-layout-c3.html` in `.superpowers/brainstorm/`):
  - CSS variables `--accent`, `--fs` (small 13px, normal 15px, large 17px) set from `theme`. Dark palette matches maison (`--bg #1f1f1f`, panels `#2a2a2a`, text `#f1f1f1`, muted `#a7a7a7`, lines `#3a3a3a`).
  - The rail and side panel are one element. Width transitions 48 ↔ 210 px over 0.28 s. When open, the ＋ becomes the accent-filled `＋ New Chat`. Contents: search box (sends `list {q}` with 250 ms debounce), Today / Last week / Older groups, context menu (right-click or 500 ms long-press) with Rename/Delete (delete confirms with `Delete "{title}"? This can't be undone.`), footer `Saved on this PC only`, and the water line with an ⓘ tooltip. Open state is sent via `sidebar`.
  - Empty state: the greeting and 4 starter cards. 📄 and 📷 open the file picker. ✍️ prefills `Help me write `, 💡 prefills `Help me decide between `.
  - Messages: user bubbles in the accent colour with file chips (images as thumbnails via `file`). Assistant replies are rendered with `DOMPurify.sanitize(marked.parse(text))` and re-rendered on each delta (throttled with requestAnimationFrame). Code blocks get a Copy button. Thinking goes in a collapsed `<details><summary>Thinking…</summary>`. Stopped replies get `(stopped)`. Error notes get a ↻ button that sends `retry`. Notes appear as centred muted lines, and water notes have a ✕ to dismiss.
  - Input: 📎 (multiple file input), textarea (Enter sends, Shift+Enter adds a new line, auto-grow to 6 lines), 🎤, and ➤ (shows ■ Stop while busy). Drag-and-drop on the window, and paste of image clipboard items, add to the pending files (chips with ✕ before sending).
  - The banner above the chat shows `status.warning` when set. The footer shows `status.footer`. When `status.ready` is false, the input is disabled with the not-ready line.
- [ ] **Step 1: Add the vendor files.** Use the current stable `marked` (MIT) and `DOMPurify` (Apache-2.0/MPL-2.0) minified builds, copied from their npm packages with exact versions. Add both to `THIRD-PARTY-NOTICES.md` with licence text.
- [ ] **Step 2: Write `chat.html/css/js` and `ChatPage.Build`.** All dynamic text goes through `textContent` or DOMPurify. No `innerHTML` with unsanitised strings.
- [ ] **Step 3: Write `ChatViewer`.** It mirrors `TerminalViewer.StartAsync`: same environment, context menus and devtools off, `WebMessageReceived` → `link.Receive`, and `NavigateToString(ChatPage.Build("webview"))`. `NavigateToString` is limited to 2 MB. If the built page is bigger, map a virtual host instead with `SetVirtualHostNameToFolderMapping` to a temp extract.
- [ ] **Step 4: Add the self-test flag `--chat`** in `RunSelfTestIfRequestedAsync`. Use a scratch `ChatHub` on `dir\chats`, with `OllamaChatBackend` if `OllamaClient.GetModelsAsync()` is non-empty, else a stub backend that streams `Hello from the self-test.` Then: host a `ChatViewer` in a test window (900×650), send "Say hello in five words." via `EvalAsync` (page function `window.maisonTest.send(text)`), wait up to 120 s for `done`, capture `chat-reply.png`, toggle the sidebar (`maisonTest.toggleSidebar()`), capture `chat-sidebar.png`, and write `CHAT: replied={bool} saved={file exists} chars={n}` to the report.
- [ ] **Step 5: Verify.** Run `dotnet build src -c Release` (expected: 0 errors), then `.\build.ps1` (expected: `BUILD OK`). Then run the built exe with `MAISON_CONFIG_DIR` set to a scratch folder: `dist\maison-<ver>.exe --selftest dist\selftest --chat`. Expected: `selftest.txt` contains `CHAT: replied=True saved=True`. Look at `chat-reply.png` and `chat-sidebar.png` against the mockup.
- [ ] **Step 6: Commit** — `"Chat: page, in-app viewer and self-test"`

---

### Task 9: Voice (local Whisper)

**Files:** Create `src/Services/Chat/Speech.cs`, `tests/Maison.Tests/SpeechTests.cs`. Modify `src/Maison.csproj`, `chat.js`, `THIRD-PARTY-NOTICES.md`.

**Interfaces:**
- Produces:
  - `static class Speech` — `string ModelPath` (`%LOCALAPPDATA%\Maison\whisper\ggml-base.bin`), `bool ModelReady`, `Task EnsureModelAsync(IProgress<double> progress, CancellationToken ct)` (downloads `https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.bin` to `.part`, then moves it; rejects files under 100 MB), `Task<string> TranscribeAsync(byte[] wav16kMono, CancellationToken ct)` (Whisper.net, language auto, returns the trimmed joined segments), `internal static bool IsWav16kMono(byte[] data)`.
  - The `ChatLink` `transcribe` delegate is wired to: `EnsureModelAsync` (sending `voice {state:"downloading", progress}`), then `TranscribeAsync` (sending `voice {state:"text", text}`), with errors sent as `voice {state:"error", text}`.
- Page: 🎤 starts recording with `getUserMedia({audio:true})` plus an AudioContext. The page downsamples to 16 kHz mono and encodes a 16-bit PCM WAV in JS. It caps recording at 2 minutes, then a second tap (or the cap) sends `voice`. On the first use while the model is missing, it shows `Downloading the speech model (about 150 MB, once)… {n}%`. If `getUserMedia` is unavailable or rejected, it shows `This browser won't let maison use the microphone here.`, plus on the portal ` Phones only allow it on a trusted (HTTPS) address; see Settings → Web portal → HTTPS certificate.` The transcript goes into the textarea (appended) and is never sent automatically.
- [ ] **Step 1: Add packages** `Whisper.net` and `Whisper.net.Runtime` (CPU), pinned. Licences go in the notices file.
- [ ] **Step 2: Write the failing tests:** `IsWav16kMono` is true for a generated 1 s 16 kHz mono 16-bit WAV, and false for 44.1 kHz stereo and for random bytes. Also an integration test, `Transcribe_silence_returns_empty_or_whitespace`, marked `[Trait("Category","Slow")]`, that skips (returns early) when `!Speech.ModelReady`.
- [ ] **Step 3: Run** `--filter FullyQualifiedName~SpeechTests`. Expected: FAIL.
- [ ] **Step 4: Implement `Speech` and the page recorder.**
- [ ] **Step 5: Run** the tests (expected: pass). Then manual check in the app: 🎤 → say "hello maison" → the text appears in the box. Run `.\build.ps1` and check the exe still starts. Note the exe size change in the commit message.
- [ ] **Step 6: Commit** — `"Chat: local voice input with Whisper"`

---

### Task 10: Simple view, Advanced Chat page, Settings, and removing `ollama run` chat

**Files:**
- Modify `src/Views/SimpleView.xaml(.cs)`, `src/MainWindow.xaml(.cs)`, `src/Views/IShell.cs`, `src/Views/SettingsView.xaml(.cs)`, `src/Models/Models.cs`, `src/Services/Launcher.cs`, `src/Views/TerminalsView.xaml.cs`, `src/Views/PoolView.xaml.cs`, `src/Services/Pool/PoolHost.cs`
- Create `src/Views/ChatView.xaml(.cs)`

**Interfaces:**
- Consumes: `ChatViewer`, `ChatHub`, `ChatStatus`, `ChatEnvironment`.
- Produces:
  - `AppConfig`: `string ChatTextSize = "normal"`, `bool ChatReadLinks = true`, `bool ChatSidebarOpen = false`. Remove `LaunchOptions.ChatVerbose/ChatThink/ChatExtraArgs`. Old config files with these keys must still load (System.Text.Json ignores unknown keys by default; check).
  - `IShell`: `Task<Launcher.Plan?> ChatPlanAsync()` (wraps `EnsureReadyAsync` + `PlanAsync`, returns null if not ready), `string AiWhere` (the existing `PoolWhere()`), `event Action? AppearanceChanged`, `event Action? StatusChanged`.
  - `ChatEnvironment` wiring: `Model` → `ChatPlanAsync()` → `(p.Url, p.Main, p.Ctx)`. `PoolUrlFor(convId)` → when `OllamaClient.IsRemote`, it calls `PoolRelay.Register("chat", $"Chat · {title}")` once per conversation (cached in a dictionary) and returns `PoolRelay.SessionUrl(id)`; otherwise `OllamaClient.BaseUrl`. `ReadLinks` → `AppConfig.Current.ChatReadLinks`. `HasVision` → `OllamaClient.HasVisionAsync` (cached inside it). `ChatStatus.Describe`'s warning is `HealthAdvice.VramWarning(StatsService.Latest)`.
- [ ] **Step 1: Simple view.** In ReadyPanel, remove the tick/title row, the four tiles, Change folder and New session. Keep `WarnBox` → move it into the chat banner (`status.warning`). Remove the WPF one. Put a `ChatViewer` in its place. In the header, put the status pill (a small WPF border with a green dot + `ChatStatus.Pill`) left of the Settings button. Remove the simple view's Qwen session start logic (`StartSessionAsync("qwen")` calls). Setup progress and Start stay unchanged.
- [ ] **Step 2: Advanced Chat page.** Add `NavChat` (icon `Chat24`, `Tag="chat"`) after Dashboard, `ChatView` hosting its own `ChatViewer`, and a `Navigate` mapping. Add "chat" to the self-test page loop.
- [ ] **Step 3: Remove the `ollama run` chat.** Remove `BtnChat`/`Chat_Click`, the `"chat"` branches in `LaunchKindAsync`/`BuildSpecAsync`/`StartCommandPreview`, `Launcher.ChatEnv/ChatCommand` and the CommandsText chat block, the Settings → Start commands "Chat" tab, the TerminalsView icon case, the PoolView/PoolHost `"chat"` agent labels, the portal `/api/launch` "chat" case, and the `index.html` Chat button. Grep `"chat"` afterwards. The only hits should be the new chat code.
- [ ] **Step 4: Settings.** Under Appearance, add "Chat text size" (Small/Normal/Large, ComboBox) and "Read links I paste" (ToggleSwitch, tooltip `When on, maison opens links in your messages and gives the page's text to the AI. The page is fetched from the internet; your message isn't sent anywhere.`). Changing the accent or text size raises `AppearanceChanged` → every `ChatViewer.PushTheme()`. Health/pool changes raise `StatusChanged` → `PushStatus()`.
- [ ] **Step 5: Verify.** `dotnet build src -c Release` gives 0 errors. `.\build.ps1 -Test` gives `SELF-TEST OK`. Check the `chat.png` page screenshot and the simple view screenshot (`--simple`) show the chat and the status pill, with no tiles. `--launchopts` still passes without the Chat tab. Run `dotnet test tests\Maison.Tests` (all pass).
- [ ] **Step 6: Commit** — `"Chat: simple view and Advanced Chat page; remove ollama run chat"`

---

### Task 11: Phone portal

**Files:** Modify `src/Services/WebPortal.cs`, `src/Services/PortalSelfTest.cs`, `src/Assets/portal/index.html`

**Interfaces:**
- Consumes: `ChatPage.Build("ws")`, `ChatLink`, the app-wide `ChatHub`.
- Routes:
  - `GET /` → authed ? `ChatPage.Build("ws")` : redirect `/login`
  - `GET /pc` → the old `index.html` (add a `‹ Chat` link to `/` in its header)
  - `GET /ws/chat` → WebSocket. Requires `Authed && SameOrigin`. A `ChatPump` like `PumpAsync`, with a 30 MB message cap and a bounded outbox (DropOldest is *not* acceptable for `conv`/`file` messages, so use Wait with a 10 s timeout and then close).
  - CSP: add `blob:` to `img-src` (thumbnails). Nothing else changes.
- [ ] **Step 1: Write the failing portal self-test checks** in `PortalSelfTest.RunAsync`: `/ws/chat` without a cookie → 403; with a cookie but a foreign `Origin` → 403; with a valid cookie + origin → `hello` gets back a `theme` message; `GET /` signed in contains `id="chat-root"`; `GET /pc` contains `Sessions`. Add these to the existing result line as `chatWs=… chatPage=… pcPage=…`.
- [ ] **Step 2: Run** `dist\maison-<ver>.exe --selftest dist\selftest --portal <pw>` with `MAISON_CONFIG_DIR` set to scratch. Expected: the new fields are false or missing.
- [ ] **Step 3: Implement the routes.**
- [ ] **Step 4: Run again.** Expected: all the new fields are true. Then manual phone check on the same Wi-Fi: sign in, land on the chat, send a message, lock the phone mid-reply, unlock, and the full reply is there. Open the same chat on the PC while the phone sends, and both stream.
- [ ] **Step 5: Commit** — `"Portal: chat is the landing page"`

---

### Task 12: Per-model speed test on the Models page

**Files:** Modify `src/Views/ModelsView.xaml(.cs)`

**Interfaces:** Consumes the existing `OllamaClient.SpeedTestAsync(string model) → SpeedResult` and `OllamaClient.UnloadAsync`.

- [ ] **Step 1: Add a "Test speed" action** to each installed model row (a button or context item, matching the row's existing action style). It shows `Testing…`, then `{TokensPerSecond} tok/s` in the row. Keep the result per model for the session. While a test runs, disable the other tests. If the model wasn't loaded before the test, unload it afterwards so VRAM isn't left full.
- [ ] **Step 2: Verify.** `.\build.ps1 -Test`, then check `models.png`. Manual: test two models and see two different numbers.
- [ ] **Step 3: Commit** — `"Models: per-model speed test"`

---

### Task 13: Docs and final check

**Files:** Modify `README.md`, `docs/DEVELOPING.md`, `AGENTS.md`, `THIRD-PARTY-NOTICES.md`

- [ ] **Step 1: Update the README** (for users). Write a chat section near the top: what it does, attachments, voice (first-use download), history, phone, the water counter, and accurate privacy wording (private on your PC; with the AI pool, stays in your home; links are fetched from the internet and can be turned off). Simple view now opens on the chat, and Qwen Code/Claude Code are in Advanced. Remove the "plain Chat" mentions and update the screenshots list (new screenshots are taken by the owner, not committed by the agent unless redacted).
- [ ] **Step 2: Update DEVELOPING.md** (technical). Add a "Chat" subsection under How it works: hub/link/page architecture, the protocol message list, storage layout, context fitting, the pool route per conversation, Whisper model location, the portal routes and CSP change. Add the new files to the project layout table and the `--chat` self-test flag. Add unit tests: `dotnet test tests\Maison.Tests`.
- [ ] **Step 3: Update AGENTS.md.** Replace "There are no unit tests" with the test command, plus a note that pure logic in `src/Services/Chat` has unit tests and the self-test is still required for UI.
- [ ] **Step 4: Full verification.** Run `dotnet test tests\Maison.Tests` (all pass), `.\build.ps1 -Test` (`SELF-TEST OK`), then the exe with `--selftest dist\selftest --chat --simple` and `--portal <pw>` under scratch `MAISON_CONFIG_DIR`. Check that `selftest.txt` has `CHAT: replied=True saved=True` and the portal chat fields are all true. Review every new screenshot.
- [ ] **Step 5: Commit** — `"Docs: maison Chat"`
