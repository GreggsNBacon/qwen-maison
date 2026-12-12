<p align="center">
  <picture>
    <source media="(prefers-color-scheme: light)" srcset="docs/logo-light.png">
    <img src="docs/logo-dark.png" alt="maison — the Qwen-tissential AI home" width="560">
  </picture>
</p>

**Run a capable AI coding assistant on your own PC, for free, with one click.**

maison sets up [Ollama](https://ollama.com) and a Qwen model sized for your graphics card, then runs **Qwen Code** or
**Claude Code** on it. No accounts, no API keys, no subscription, and nothing you type leaves your computer.

![Dashboard](docs/screenshot-dashboard.png)

## What it does for you

- **One button to get started.** Press **Start** and maison installs everything it needs, picks the right model for your
  GPU and opens a chat you can use straight away. It tells you what it's doing at every step, and skips anything you already have.
- **A chat anyone can use.** Ask things and get answers. Drop in a PDF, Word file or screenshot, paste a link, or press the
  microphone and talk (speech is turned into text on your PC; the first use downloads a speech model of about 150 MB).
  Chats are saved on your PC, and the same ones are on your phone.
- **Private and free.** The AI runs on your own graphics card. After setup it works offline, with no usage limits and
  no per-token bills.
- **Claude Code and Qwen Code, locally.** Use the coding agents you know against your own model. Your normal Claude Code
  setup isn't touched.
- **No "out of tokens" surprises.** maison tells each agent how much the local model can really hold, so long sessions
  are summarised in time instead of failing halfway.
- **Terminals built in.** Agents run in tabs inside the app, without flicker. Pop a session out into its own window, and
  get a notification when an agent finishes and is waiting for you.
- **See what your PC is doing.** Live gauges for the GPU, memory, CPU and power show how much of each the AI is using.
  If another app is hogging graphics memory and slowing the AI down, maison warns you and shows which app it is.
  It also tells you if a model crashed because your NVIDIA driver is too old.
- **Models made easy.** Browse models that fit your GPU, install them with a progress bar, and see which ones you
  haven't used in a while so you can free up disk space. You can even move all models to a bigger drive.
- **Big models, if you're patient (experimental).** In **Settings → Big models**, switch on [AirLLM](https://github.com/lyogavin/airllm)
  to run models far too big for your graphics card in Chat. It reads the model one layer at a time from disk, so it needs a lot of
  disk space (hundreds of GB) and answers slowly (seconds per word). Off by default; nothing extra is installed until you turn it on. On a graphics card with less than 8 GB, maison suggests it once.
  Only Chat uses it; Claude Code and Qwen Code keep using your normal model.
- **Updates that install themselves (optional).** maison tells you when a new version is out. Turn on **Install updates
  automatically** in Settings and it downloads the new version, checks it, installs it when you next close maison, and goes back to
  the old one if the new one won't start. The AirLLM add-on can update the same way.
- **An AI pool for the whole house.** Run models on the PCs with the best graphics cards and use them from your laptop or
  other PCs. maison finds them on its own, sends work to whichever is free, and lets you manage their models from one page.
- **Use it from your phone.** Chat, check on a long task, or type to the agent, from your phone's browser on your home Wi-Fi.
  It needs a username and password (and, if you like, a code from an authenticator app), and it's encrypted.
- **Simple or advanced.** New users get one Start button and then the chat. Flip **Advanced** for the full
  controls: model and context choice, permissions, start-command options, extensions, colours and more.

| Simple view | Terminals | Phone |
|---|---|---|
| ![Simple view](docs/screenshot-simple.png) | ![Terminals](docs/screenshot-terminal.png) | ![Phone portal](docs/screenshot-portal.png) |

## Install

### What you need
- **Windows 10 or 11, 64-bit.**
- **A graphics card with plenty of memory.** NVIDIA is recommended (the GPU gauges need it). maison picks a model that
  fits your card:

  | GPU memory (VRAM) | Model maison installs | Download |
  |---|---|---|
  | 24 GB (e.g. RTX 3090 / 4090) | qwen3.8:27b | ~18 GB |
  | 10–16 GB | qwen3.5:9b | ~6.6 GB |
  | 6–8 GB | qwen3.5:4b | ~3.3 GB |
  | No GPU / under 6 GB | qwen3.5:4b or 2b on the CPU | ~3 GB (slow) |

- **Free disk space:** about 2 GB for the tools, plus the model.
- **Internet** for the first setup only.

### 1. Download
Download **`maison-<version>.exe`** from the [latest release](https://github.com/GreggsNBacon/qwen-maison/releases/latest).
It's a single file with nothing else to install, so put it wherever you like, e.g. your Desktop.

### 2. Run it
Double-click it. The exe isn't code-signed, so Windows SmartScreen may say **"Windows protected your PC"**: click
**More info**, then **Run anyway**. This happens only the first time.

> To check the download, compare `Get-FileHash .\maison-<version>.exe` (in PowerShell) with the SHA-256 in the release notes.

### 3. Press Start
maison installs, in order:
1. **Ollama**, the engine that runs AI models (about 1.6 GB).
2. **A Qwen model** for your GPU (the big download).
3. **Claude Code**, from Anthropic's official installer.
4. **Node.js**. Windows asks for permission once, so click **Yes**.
5. **Qwen Code**.

If a step fails, press **Try again**, or **Show details** to see what went wrong.

### 4. Use it
When you see ✓ **Qwen is ready**, type what you want done into the terminal. **Change folder** picks the project it
works on. Turn on **Advanced** (top right) for everything else.

Windows may ask whether maison can use the network. That's only needed for phone access; allow **Private networks** if
you want it.

## Using maison

**Simple view.** The chat, and nothing else to learn: a status pill says where the AI is running, and a banner warns you
if something is slowing it down. The **Settings** button at the top opens all of maison's settings in their own window.

**Chat.** Press **＋** for a new chat and **☰** for your earlier ones (right-click or long-press to rename or delete).
Attach up to five files with 📎, drag them in or paste a picture. When you paste a link, maison fetches that page so the AI
can read it; turn this off in Settings if you don't want it. A small counter shows the data-centre water you didn't use.

**Advanced view:**
- **Chat**: the same chat as the simple view.
- **Dashboard**: health checks with one-click fixes (Start, Restart, Repair Ollama), live gauges, and launch buttons for
  Claude Code and Qwen Code. Choose the model, how much it can keep in mind (context window; the default, **Model maximum**, uses the most the model supports, with 32K to 256K if you want less), the project
  folder, where it opens (a tab, Windows Terminal or PowerShell) and what the agent may do without asking.
- **Terminals**: all sessions in tabs. Paste with Ctrl+V; copy by selecting and right-clicking. A dot on a tab means that
  agent has finished and is waiting.
- **Models**: install, use or delete models; a catalog that shows what fits your GPU; "stale" badges for unused models.
- **Setup**: install, reinstall or uninstall each part separately.
- **System**: detailed CPU, memory and GPU information, and which apps are using graphics memory.
- **Extensions**: add skills and plugins to Qwen Code, including Claude Code plugin marketplaces. The page lists what is
  installed (active or not, with its skills, commands and tools), flags updates, and remembers the marketplaces you add.
- **A browser for Qwen Code.** Qwen Code gets its own hidden Edge window to open pages that need JavaScript, plus a quick page
  reader for plain pages and online files, so it never has to borrow your browser. The browser needs Node.js and Edge; both can
  be switched off in Settings → Start commands → Qwen Code.
- **Settings**: accent colour, terminal colours and font size, notifications, start-command options, where models are
  stored, the AI pool, starting with Windows (optionally minimised), update checks, and phone access.

Every button has a tooltip explaining what it does.

## Phone access
1. In **Settings → Web portal**, set a username and password, turn the portal on, and press **Fix Windows Firewall** if maison
   shows the warning (one admin prompt; it opens just the portal's port, for your home network only).
2. On your phone (same Wi-Fi as the PC), **scan the QR code** in Settings with the camera and tap the link. Or type the
   address shown, e.g. `https://192.168.1.20:<port>`. Your browser will warn
   that the certificate isn't trusted, because maison made it itself. Check that the fingerprint matches the one in
   Settings, then continue.
   Typed the address without `https://`? maison redirects plain `http://` to the secure address instead of dropping it.
   Settings also shows when a device last reached maison, which tells "never arrived" (wrong Wi-Fi, guest network, VPN)
   apart from "arrived but the browser refused the certificate".
3. Sign in once; that phone stays signed in until you sign it out in Settings.

**Two-step sign-in (recommended).** In **Settings → Web portal → Two-step sign-in**, press **Set up**, scan the code with an
authenticator app (Google Authenticator, Microsoft Authenticator, Aegis…) and type back the 6-digit code it shows. From then on
signing in also asks for the current code. Turn it on before you ever open the portal to the internet.

**Outside your home.** Turn on *Allow connections from outside my network* and forward the portal's port on your router to this
PC. The QR code and address list then show your public address (maison looks it up with api.ipify.org, only while that switch is
on). Turn on two-step sign-in first.

**Typing just `maison/`.** With *Also answer without a port number* on, maison also uses the standard web ports, so no `:port` is
needed. For the short name, **Settings → Web portal → Name this PC "maison"** renames the PC (after a restart); most routers then
share that name with your phones, so `maison/` works. maison can't change your router's name list itself.

**Put maison on your home screen.** On Android (Chrome) use ⋮ → *Install app*; on iPhone (Safari) use Share → *Add to Home
Screen*. You get the maison icon and a full-screen window with no browser bar. Phones only treat it as a real app when
they trust the HTTPS certificate, and maison's own certificate is self-signed, so without more setup you get a plain
shortcut. For the full app, give maison a trusted certificate: in **Settings → Web portal → HTTPS certificate** choose a
`.pfx` for a domain name that points at your PC (a free Let's Encrypt certificate works), then open the portal by that name.

**Phone can't connect?** Windows' own "allow maison?" prompt often allows only *Public* networks and only that one exe file, so
phone access can stop working when your network is Private or maison moves or updates. **Fix Windows Firewall** replaces that
with a rule for the portal's port that covers your home network (and Tailscale), whichever copy of maison is running.

You see the same live sessions as on the PC (type on either), plus stats and a key bar with Esc, Tab, Ctrl+C and arrows.

Is it safe? Connections are encrypted, the password is stored only as a strong hash, the login never says which of username, password or code was wrong, repeated wrong guesses are locked
out, and by default only devices on your home network (or a VPN like Tailscale) can connect at all.

## The AI pool: use your other PCs' AI
Run the model on the PCs with good graphics cards, and use them from any PC at home: like Claude Code with a model in
the cloud, except the "cloud" is your own PCs. With more than one AI PC, a busy one hands work to a free one.

1. **On each AI PC:** in **Settings → AI pool**, turn on **Share this PC's AI with my other PCs**. Windows asks for
   permission once. maison shows a 6-digit pairing code. Keep maison running there: **Settings → Start with Windows**
   (with **Start minimised**) does that for you.
2. **On your other PC:** open the **Pool** page (or, in the simple view, click **Use its AI instead**). AI PCs at home
   show up by themselves, with no addresses to type. Enter each one's code and press **Add to pool**, then turn on **Pool**
   in the title bar (the same switch is on the Dashboard, the Pool page and in Settings).

**Include this PC** (on the Dashboard and the Pool page) decides whether the PC you're at also takes work while the pool
is on. Your own models are always listed on the Models page and in the Dashboard's model list, and with the pool on each
model says which PC has it (e.g. "on GPU-PC, this PC"). Hover over any switch or button for what it does.

The Pool page shows each AI PC's graphics card and whether it's free or busy, which agents are using it (from which
PC), and its models. You can install or remove models on it, or set the whole PC up (Ollama and a model sized for its
GPU) from where you sit.

Agents work on the files of the PC you're at; only the model's thinking happens on an AI PC. Each session stays on one
AI PC while that PC is free, so replies start quickly, and moves to another if it gets busy or switched off.

Is it safe? Only PCs you've paired with the code can use an AI PC, connections are encrypted, and maison only opens its
ports to your home network (and Tailscale), never the internet. Ollama itself stays private to each PC.
## Troubleshooting

**The AI is extremely slow or never finishes.** Usually another app is using graphics memory the model needs, so Windows
pushes part of the model into normal RAM and it slows to a crawl. maison shows a warning naming the app. Close it (or
turn off its overlay or instant replay; the NVIDIA App's overlay is a common one), or pick a smaller context window on
the Dashboard.

**An AI PC doesn't show up, or shows Offline.** Check that PC is on and awake, that maison is running there with sharing
turned on, and that both PCs are on the same network. Windows must treat that network as Private; maison offers to set
this when you turn sharing on. On another network (e.g. Tailscale), add it by name under **Not listed?** on the Pool page.

**Something isn't installed or won't start.** The Dashboard's health checks say what's wrong. **Repair Ollama** fixes a
broken Ollama update, and **Setup** can reinstall any part.

## Updating and uninstalling
- **Update:** maison checks GitHub for a newer version when it starts and once a day (turn this off, or **Check now**,
  in **Settings → Updates**). When there is one, an **Update to …** button appears in the title bar and opens the download
  page. Download the newer `maison-<version>.exe`, close maison, run the new one and delete the old one (recreate any desktop shortcut with the
  **Desktop shortcut** button). Your settings and models are kept.
- **Uninstall:** optionally use **Uninstall** on the parts you don't want in **Advanced → Setup**, then delete the exe
  and the settings folder `%APPDATA%\Maison`. Models live in `%USERPROFILE%\.ollama\models` (unless you moved them);
  delete that folder to get the disk space back.

## Build it yourself
With the [.NET 10 SDK](https://dotnet.microsoft.com/download) installed:
```powershell
git clone https://github.com/GreggsNBacon/qwen-maison.git
cd qwen-maison
.\build.ps1
```
That makes `dist\maison-<version>.exe`. Or open the folder in maison and ask Qwen Code to *"build maison and run the
self-test"*: the repository includes instructions for AI agents. Details, testing and how it works:
[docs/DEVELOPING.md](docs/DEVELOPING.md).

## Credits
- **[AirLLM](https://github.com/lyogavin/airllm)** by [lyogavin](https://github.com/lyogavin) and contributors (Apache-2.0) is what makes
  **Big models** work: it runs models far larger than your graphics card's memory by loading them one layer at a time. maison
  downloads it, unmodified, only when you turn big models on.

## Legal
- **Unofficial.** maison is an independent project. It isn't affiliated with, endorsed by or sponsored by Anthropic,
  Alibaba Cloud / the Qwen team, Ollama or NVIDIA. "Claude", "Claude Code", "Qwen" and "Ollama" are trademarks of their
  owners. They're used here only to name the tools that maison installs and launches.
- **Nothing is redistributed.** Setup downloads Ollama, Claude Code (Anthropic's official installer), Node.js, Qwen Code
  and models from their official sources. Each one is covered by its own licence and terms, which you agree to when you use it.
- **Claude Code runs unmodified**, exactly as Anthropic publishes it. Your normal `claude` setup is untouched. maison never
  asks for, stores or passes on Claude account credentials. For local sessions it only points Claude Code at your own
  Ollama server (`ANTHROPIC_BASE_URL`), the setup Ollama documents.
- **Third-party code** bundled in the exe (xterm.js, WPF UI, .NET, WebView2) is listed with its licences in
  [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
