<p align="center">
  <img src="assets/ember-banner.png" alt="Ember — the compatibility launcher for AMD and NVIDIA" width="100%">
</p>

<h3 align="center">The compatibility launcher for AMD and NVIDIA.</h3>
<p align="center">Discover, install and run community Xbox Series compatibility builds made for your AMD or NVIDIA card.</p>

<p align="center">
  <a href="../../releases/latest"><img alt="Download" src="https://img.shields.io/github/v/release/HeavyFeetDev/ember-launcher?label=download&color=FF2E63&style=for-the-badge"></a>
  <img alt="Windows" src="https://img.shields.io/badge/Windows-10%20%7C%2011-1a1a24?style=for-the-badge">
  <img alt="License" src="https://img.shields.io/badge/license-GPL--3.0-FF8A2B?style=for-the-badge">
  <a href="https://buymeacoffee.com/emberlauncher"><img alt="Buy me a coffee" src="https://img.shields.io/badge/buy%20me%20a%20coffee-support%20Ember-FFDD00?style=for-the-badge&logo=buymeacoffee&logoColor=black"></a>
</p>

---

Ember is a desktop launcher for the community compatibility layers that run Xbox Series titles on Windows (larp, larp-amd, LarpCity and the VIctory family of forks). It started for **AMD** cards and now supports **NVIDIA** too: it detects your graphics card, lists only the builds people actually run on it, installs only that vendor's downloads, and keeps your own builds, saves and settings out of the way of updates.

> Ember contains **no game files** and no compatibility layer of its own. It downloads the forks you choose from their own GitHub releases. You need your own copy of the game.

## Features

**Discover — live, for your card**
- The live [PortWatch](https://portwatch-vi.xyz) board, filtered to builds with reports from your card's vendor: lab score, fps on AMD or NVIDIA, crash rate, VRAM, RT, how many testers it works for. Refreshes every minute.
- **Graphics card setting** (Settings): Auto follows the card in your PC, checked at every start; AMD or NVIDIA keeps that vendor's builds whatever the card. NVIDIA mode has its own green look and a blue-green-red fire.
- Every card is also the installer: open a fork, pick any release, install.

**Servers — play together**
- The public servers of [AmericasM](https://americasm.tech), a separate multiplayer program, with their players, tags and a search.
- **Join** opens AmericasM on that server, if it's installed; it starts the game with its own build and settings. Ember contains and downloads nothing of it. The list is read from americasm.tech only when you open the page.

**Install anything, side by side**
- Releases are downloaded from GitHub and checked against GitHub's SHA-256 before anything is installed.
- When a fork publishes separate packages per GPU (AMD / NVIDIA / Intel Arc / Linux), Ember only offers the one for your card.
- Forks that publish no downloads can be built from source (git + cargo).
- **Mirrors**: forks that keep a copy of their releases off GitHub (VODKA on git.gtahub.st) still install if GitHub is down or removes them. Ember tries GitHub first, then the mirror, with the same SHA-256 checks.
- Builds that ship their own runtime downloader (VODKA's `get-runtimes.ps1`) get what your card needs at install: the DirectX 12 runtime, FSR, and on NVIDIA also DLSS and Streamline (frame generation, Reflex). The Runner tab shows each one and can fetch what's missing.
- Every version gets its own folder. Saves, settings and the shader cache are shared per fork, so switching versions keeps your progress.

**Your builds stay yours**
- Each version shows its **OFFICIAL** build and any **CUSTOM** builds you add (your own `larp.exe` variants). Play runs whichever you choose — nothing is copied or renamed.
- Auto-update installs new official releases *beside* your current ones, never while you play, and never touches custom builds.

**Tune every option**
- **Graphics**: every game setting in `settings.ini`, generated from the file's own documentation, with search.
- **Runner**: the larp `options.ini` (HDR, paper white, wave lanes, pipeline wait, Anti-Lag 2, game TAA, frame generation…), limited to the options that version understands.
- **Profile**: console (Series X/S), skip intro, extra arguments and environment variables per version.

**Built to feel premium**
- **Key art** in the header: a picture per fork (your own, the fork's README art, or the game's splash from your own game folder — never copied or shipped), with mouse parallax, a slow zoom and a crossfade between builds. The header's colours follow the picture.
- **Settings in tabs** (General, Achievements, Hardware, Updates, About) with a search across all of them. **Hardware** checks this PC (graphics card and driver, video memory, Windows, memory, processor, disk space, page file, Bottom-up ASLR, game folder) and says what to fix; **About** has credits, licences and every shortcut.
- **Glass**: the art glows, blurred, behind the whole window; translucent cards with a bright top edge and soft shadows, a sliding tab highlight, glass menus and toasts, faint film grain, over Windows' Acrylic or Mica backdrop, the built-in **Smoke** picture, or a picture of your own.
- **Real-time fire**: press on the header to light a flame, hold and drag to carry it; let go and it burns out. Simulated like fire in games (heat that rises and cools into flickering tongues, sparks), drawn as one small image.
- A splash where the Ember mark ignites, a flare when you press Play, shimmer placeholders while things load, pages that slide in card by card.
- **Command palette (Ctrl+K)**: play any build, open any tab, jump to any setting by name.
- **Welcome flow** on first start: find your game folder (checked), install the best-rated build for your card on PortWatch in one click, pick backdrop, music and sounds.
- **Launch screen**: after Play, Ember shows the build igniting with live steps (shaders ready, starting, waiting for the game's window), then steps aside.
- **Build cards with art** in the sidebar, a glowing ring on the build that's playing, and **right-click menus** on builds: play, play without mods, graphics, mods, open folder, desktop shortcut, uninstall.
- A game-menu look: **Bebas Neue** headings with an ember bar on every section, **Montserrat** for everything else, and a Pricedown-style **EMBER** wordmark.
- Micro-interactions: cards lift under the cursor, buttons give when pressed, header chips fade in one by one, Stats numbers count up. Empty pages get a line-art flame and the next thing to do.
- **Stacked notifications** with icons and actions ("installed · Play now"), which wait while you read them.
- Windows 11 **Snap Layouts** on the maximize button, and **taskbar progress** while something downloads.

**Play from anywhere**
- Right-click Ember on the taskbar for **Play <build>** for every installed build, the last one played first; or make a **desktop shortcut** per build (Profile tab). Both start the game through Ember. A second start of Ember brings the open one forward.
- Optional **tray icon** (off by default): the build you played last and the same without mods, Stop game and Quit. Ember shows its own icon on the taskbar instead of among Windows' hidden icons.
- **While playing**: keep Ember open, minimize it, or swap it for a small glass **mini bar** with the build, time, FPS and Stop.

**Knows how you play**
- **Continue playing** on Discover: your last version, session length and latest save, one click to jump back in.
- **Stats tab**: time played, play time per day, and the **frame rate in the world for every session** (average and low), coloured by build and labelled with what it was set to (FSR mode, fast paths, HDR, Series S), so you can compare builds and settings.
- **Compare builds** (Stats): every build of a fork side by side from its recent sessions: fps, low, 1% low, CPU time per frame and per 1,000 draws, and hitches, with the best value in each column highlighted.
- **Live performance** while you play: fps (colour-coded), frame time, VRAM and RAM, right under the Play button.

**A cache per build**
- Every build, official or custom, keeps its own shader and pipeline cache, so switching builds never rebuilds shaders again; the game's streamed data stays shared. Each build shows **SHADERS READY** or **FIRST START BUILDS SHADERS**.

**Saves**
- Your fork's saves at a glance, **Back up now**, and an automatic backup before every Play (newest 15 kept; your own backups are never removed).
- Restore any backup, import a save zip or folder, or install a community **save pack** (chapter starts, story percentages). Every replace backs up your current saves first and is unpacked safely beside them before swapping.

**Achievements, built in**
- [Local Achievements](https://github.com/Kindeeer/local-achievements) by **Kindeeer** comes with Ember and is on by default: unlock notices with Xbox, PlayStation or Steam style sounds, the full list on **Home** (or the pad's Xbox / PS button), a 100% checklist and a map of Leonida.
- On every build on larp's engine, also with *Play without mods*, with **one progress for all builds**. Kept on your PC only: no account, no network.
- Ember downloads it from his releases (about 20 MB; the 623 MB of map photos only if you want them: it asks, and Settings > Achievements > Map photos changes it), checks every file against its SHA-256, resumes broken downloads, and only fetches what changed in an update. Its `LICENSE` ships with it.
- An **Achievements tab** on every build shows what you've unlocked, out of all 55, with points and dates: the same progress whichever build you pick. With Kindeeer's own icon for each (fetched from his repository with the mod), or your own pictures (Achievement images, named by number).
- Its settings are in Ember too (Settings > Achievement settings), with **style presets** (Xbox, PlayStation, Steam, Minimal, Original): the open key and controller buttons, notices, sounds, the list and the checklist, without starting the game. Ember moves the open key from F7 to Home once, because F7 is first-person view in larp-amd.
- Turn it off in Settings > Achievements, where you can also [support Kindeeer on Ko-fi](https://ko-fi.com/kindeeer).

**When a build crashes**
- Ember opens a window that says the likely cause in plain words and what to try: the graphics card stopping ("device removed"), a build made for NVIDIA cards on an AMD card (with its AMD fork one click away), Windows' Bottom-up ASLR turned off, or running out of memory. It also has the log lines that matter and a report zip.
- The causes live in [`crash-rules.json`](crash-rules.json), which Ember fetches at startup, so new ones reach everyone without a new release.
- In AMD mode, builds made for NVIDIA cards only carry an **NVIDIA BUILD** tag on Discover and a note on their page.

**Mods from PortWatch**
- The Mods tab browses [PortWatch's mod list](https://portwatch-vi.xyz/mods/) live (other launchers left out): banners, categories, stars and likes, the latest release, and **"Works on <this build>"** from players' reports. Filter, sort by trending, most liked, newest or works here, and search.
- Mods made for larp's mods folder install in one click (checked against GitHub's SHA-256), with on/off, update and remove, and an **Update all** card. Others get **Get it**, or drop their `.zip` / `.dll` / `.asi` onto Ember to install them into the right folder.

**Mods for each build**
- **Mods for this build:** a catalog ([`catalog/mods.json`](catalog/mods.json)) of trainers and mods with the runtimes they work with. Each build only sees what works with it, and only when the mod's latest release has a download for it.
- One-click **install, update, on/off and remove**, placed exactly as each mod's own installer does, SHA-256 checked. Ember never overwrites larp's own files or your own mods, and refuses mods whose loaders clash.
- **Mod profiles:** save named sets of mods and switch between them in one click (built-in *Vanilla*).
- **Play without mods** for one run, leaving your mods as they are. Every `.dll` / `.asi` you add yourself gets an on/off switch too.

**Presets, news and pictures**
- **Graphics presets**: Performance, Balanced and Quality in one click, plus your own saved presets; each session's preset shows on the Stats tab.
- **What's new**: a build's release notes on its page, a card with **Install** when a newer release is out, and **NEW** on Discover for builds you haven't seen.
- **Gallery**: press **F12** while playing (or Ctrl+F12, F11, or off) to capture the game into the fork's folder; Xbox Game Bar captures show too. Full-window viewer with Copy and Show in folder.
- A **downloads panel** for installs, mods and components; optional quiet **sounds** made by Ember itself (off by default); **Motion: Reduced** for a still Ember (or Auto, following Windows).

**Controller and music**
- **Xbox controller**: D-pad or stick to move (a glowing ring shows where), A to press, B back, LB/RB tabs, LT/RT builds, Start to play, Y to search, View for Discover. Only read while Ember is the focused window.
- **Ember's theme** by HeavyFeet (Settings > Launcher music, off by default): a seamless loop that pauses while you play and when Ember is minimized.

**When something goes wrong**
- After a run that ends with an error: the warnings and errors from the log, **Zip logs for a report** (your Windows user name removed) and a link to the fork's issues.

**Clean uninstall**
- Removes a version completely, with a clear choice (and sizes) for its shader cache, logs, saves and custom builds. Ember never deletes anything outside its own `forks` folder.

**Discord**
- Shows *Playing Ember* with the fork, build and game version you're running and a timer. Detects Discord automatically; the game's name is never shown.

**Light on your PC**
- Ambient motion runs at 30 fps and stops completely when Ember isn't the focused window or a game is running; the fire only runs while it burns. Idle, Ember uses about 0.1% of the CPU, and nothing while you play.

**Updates itself**
- Ember checks its own GitHub releases, downloads a new version in the background (checked against GitHub's SHA-256) and installs it when it restarts — or right away with *Restart* in the bottom-left corner. Never while you play; can be turned off in Settings.

## Screenshots

<p align="center"><img src="assets/screenshots/splash.png" alt="Ember splash" width="70%"></p>

**AMD and NVIDIA.** Ember picks the builds for your card. NVIDIA mode has its own green look and a blue-green-red fire.

| AMD | NVIDIA |
|---|---|
| ![Discover on AMD](assets/screenshots/discover.png) | ![Discover on NVIDIA](assets/screenshots/discover-nvidia.png) |
| ![LarpCity's AMD downloads](assets/screenshots/install.png) | ![LarpCity's NVIDIA downloads](assets/screenshots/install-nvidia.png) |
| ![The fire on AMD](assets/screenshots/fire-amd.png) | ![The fire on NVIDIA](assets/screenshots/fire-nvidia.png) |

| Library & builds | Discover |
|---|---|
| ![Builds](assets/screenshots/builds.png) | ![Discover](assets/screenshots/discover.png) |
| **Install a version** | **Clean uninstall** |
| ![Install](assets/screenshots/install.png) | ![Uninstall](assets/screenshots/uninstall.png) |
| **Saves & save packs** | **Mods** |
| ![Saves](assets/screenshots/saves.png) | ![Mods](assets/screenshots/mods.png) |
| **Every game setting** | **Settings: graphics card** |
| ![Graphics](assets/screenshots/graphics.png) | ![Settings](assets/screenshots/settings.png) |

## Download

**Installer (recommended):** get `EmberSetup-<version>.exe` from the [latest release](../../releases/latest) and run it. Choose where Ember goes (no admin needed; builds you install later go in a `forks` folder there, so pick a drive with space) and whether you want desktop and Start menu shortcuts. Ember then shows up in Windows' **Apps** list, where you can uninstall it, optionally with all its builds, saves and caches. Settings has the same **Uninstall** button.

**Portable:** get `Ember-<version>-win-x64.zip`, unzip it anywhere and run `Ember.exe`.

Then set your game folder in **Settings**, open **Discover** and install a build. Both kinds update themselves.

Windows 10 or 11, 64-bit. The release is self-contained: no .NET install needed. Building forks from source additionally needs [Git](https://git-scm.com) and [Rust](https://rustup.rs).

## How it works

```
Ember.exe
forks/
  iceboerg00-larp-amd/          one folder per fork
    amd-4.6.1/                  one folder per version (scarlet-install.json marks the official build)
      bin/larp.exe              OFFICIAL
      bin/larp.my-build.exe     CUSTOM (yours)
      options.ini
    data/                       saves + settings.ini, shared by all versions of the fork
    cache/                      shader / pipeline cache, shared
    logs/
```

For larp packages Ember starts the chosen `larp*.exe` directly with the same `LARP_*` environment the package's own `launch.ps1` would set from `options.ini`, plus your per-version extras. Single-program forks are started with an argument template (`run "{game}" --execute` by default).

### Command line

| | |
|---|---|
| `Ember.exe --install owner/repo [tag]` | install a release without the window (newest full release without a tag) |
| `Ember.exe --uninstall owner/repo tag` | remove a version and everything of it |
| `Ember.exe --tab Discover --snapshot out.png` | render a page to a PNG (docs, bug reports); `--select owner/repo` picks the build |
| `Ember.exe --select owner/repo --launch-plan out.txt` | write what Play would start (program, arguments, settings) without starting it |

## Building

```powershell
dotnet publish Ember.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish
```

Requires the .NET 8 SDK. No NuGet packages.

## Support Ember

Ember is free and open source, built and tested on a Radeon PC in spare time. If it saved you some time, you can [buy me a coffee](https://buymeacoffee.com/emberlauncher) ☕ — it keeps updates coming.

<a href="https://buymeacoffee.com/emberlauncher"><img src="https://img.buymeacoffee.com/button-api/?text=Buy%20me%20a%20coffee&emoji=%E2%98%95&slug=emberlauncher&button_colour=FF5F5F&font_colour=ffffff&font_family=Inter&outline_colour=000000&coffee_colour=FFDD00" alt="Buy me a coffee" height="44"></a>

## Credits

- Ember's theme music (Settings > Launcher music): an original track by **HeavyFeet**.
- The **EMBER** wordmark is fixed artwork made with *Pricedown* by [Typodermic Fonts](https://typodermicfonts.com); the font itself is not included.
- Fonts: [Bebas Neue](https://github.com/dharmatype/Bebas-Neue) (Dharma Type), [Montserrat](https://github.com/JulietaUla/Montserrat) and [Outfit](https://github.com/Outfitio/Outfit-Fonts), all under the SIL Open Font License (see `Fonts/`).
- **Achievements**: [Local Achievements](https://github.com/Kindeeer/local-achievements) by **Kindeeer**, built into Ember with his permission. GPL-3.0-or-later: Ember downloads it from his GitHub releases together with its `LICENSE`, which is kept beside the DLL in every build it is placed in. The banner in Settings > Achievements is from his project. If you enjoy it, [support him on Ko-fi](https://ko-fi.com/kindeeer).
- Live data: [PortWatch](https://portwatch-vi.xyz) community reports.
- Community save packs: the `saves` folder of [isaac-btw/AmericasLauncher](https://github.com/isaac-btw/AmericasLauncher/tree/HEAD/saves).
- Mods in the catalog belong to their authors; each entry links to its repository and license.
- The compatibility layers Ember installs belong to their authors — see each fork's repository and license.

## Disclaimer

Ember is an independent community project. It is not affiliated with, endorsed by or sponsored by AMD, NVIDIA, Microsoft, any game publisher, PortWatch, or the authors of the forks it lists. AMD and Radeon are trademarks of Advanced Micro Devices, Inc. NVIDIA and GeForce are trademarks of NVIDIA Corporation. Forks are third-party software that run on your PC; review a project before you install or build it.

## License

[GPL-3.0](LICENSE)
