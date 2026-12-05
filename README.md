# Usage Bar

**Your AI limits, with a little bounce.**

Usage Bar keeps your Claude Code and Codex CLI gauges on the edge of your screen. Hover to see what's left and when each limit resets. Move your pointer back to your editor and the bar tucks itself away.

[Download for Windows 11 x64](https://github.com/HusseinShukri/usage-bar/releases/latest). The [macOS and Linux builds](https://github.com/HusseinShukri/usage-bar/tree/feature/linux-macos) are in testing and aren't on the Releases page yet.

[Install and first-run notes](#get-it) · [What it reads](#what-it-reads-and-what-it-never-does)

[![Latest release](https://img.shields.io/github/v/release/HusseinShukri/usage-bar)](https://github.com/HusseinShukri/usage-bar/releases/latest)
[![Release check](https://github.com/HusseinShukri/usage-bar/actions/workflows/release-check.yml/badge.svg)](https://github.com/HusseinShukri/usage-bar/actions/workflows/release-check.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

![Hovering opens the gauges and reset times; moving away folds the bar back into the screen edge](docs/images/usage-bar.gif)

Slide the bar along the edge until it's right where you want it. To give it a new home, pull it loose. Now you've got a drop of liquid under your pointer. Flick it at another free edge and it splashes into place. Try a bank shot off the taskbar on the way.

![A liquid drop bounces off the Windows taskbar and splashes into a bar on the top edge](docs/images/throw.gif)

Small bar, small appetite: the Windows app is one native executable, about 7 MB on disk. In our [Windows idle test](#resource-use) it used about 1 MB of resident RAM before the first hover (about 5 MB of private commit), with almost no CPU use. Opening the bar or Settings takes more.

> **Status: early release for Windows.** The installer and portable executable are unsigned. Usage Bar is independent of Anthropic and OpenAI. The Windows release reads usage from undocumented endpoints that may change.

## What you get

![The bar closed, open, as a slim edge, and with colour-blind safe colours, each with its red outline](docs/images/side-bar.png)

- **Up to three rings per provider.** Each ring shows a 5-hour, weekly or other limit reported by the service. A ring turns red below 15% remaining. Open the bar to see any other enabled limits.
- **Reset times and a forecast.** The open view shows when each limit resets and warns when you are on course to run out first.
- **Park it where you like.** Give the drop a gentle toss to watch it bounce. If you leave it resting on the desktop, click it and it heads for the nearest free edge.

  ![The bar docked as a horizontal strip along the top of the screen](docs/images/top-strip.png)

- **Stays out of the way.** Pick how it rests from four pictures: always open, gauges, a slim sliver, or a sliver that opens on click. It can hide while a fullscreen app is in front.
- **Customize by dragging.** One settings window with a live preview on top and two tabs, Look and Behavior, where every choice is a picture tile. In the preview you drag the bar to another screen edge, pull the dot on its inner edge to resize it, drag the text around its gauge, drag a gauge to reorder providers, click a ring to pick its colour, and add or remove a provider right on the picture.
- **Colour-blind safe palette** (Okabe-Ito) with a broken ring and a `!` as non-colour cues, and a mono mode.
- **An outline in your colour.** A thin line runs round the bar, red at first. On the Look tab you turn it off or pick one of nine colours.

![The settings window on its two tabs, Look and Behavior, with the live preview on top](docs/images/customize.png)

## Get it

For macOS and Linux, see the [setup and testing guide](https://github.com/HusseinShukri/usage-bar/blob/feature/linux-macos/packaging/unix/UNIX-SETUP.md). It covers Apple silicon and Intel Macs, and x64 and ARM64 Linux desktops. Testing on those systems is still pending.

For Windows 11 x64, choose a [release download](https://github.com/HusseinShukri/usage-bar/releases):

| File | What it does |
|---|---|
| `UsageBar-<version>-win-x64.msi` | **Installer.** Installs for your user only (no administrator prompt) into `%LOCALAPPDATA%\Programs\UsageBar`, adds a Start menu shortcut and an entry under Installed apps, and starts the bar. |
| `UsageBar-<version>-win-x64.zip` | **Portable.** Unzip anywhere and run `UsageBar.exe`. |

Both hold the same single native exe: no .NET needed. Each has a `.sha256` file next to it. Windows shows a SmartScreen warning the first time ("More info", then "Run anyway"), because the files are not signed.

For live usage, sign in to Claude Code, the Codex CLI, or both on the same Windows 11 x64 PC. To try the bar with sample data instead, run `UsageBar.exe --demo`.

**First launch in v0.2.2:** If there are no saved settings yet, the bar can open without its provider gauges, even when you're signed in. A blank bar does not mean you've run out of usage.

Right-click the bar or the tray icon for settings; a left click on the tray icon hides or shows the bar. "Start at login" is on the Behavior tab. To remove it, uninstall "Usage Bar" under Installed apps (or delete the unzipped exe). Your settings in `%LOCALAPPDATA%\UsageBar` are kept; delete that folder too if you want them gone.

**Build it yourself:** needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) and the MSVC linker (Visual Studio or Build Tools with the C++ workload).

```powershell
git clone https://github.com/HusseinShukri/usage-bar.git
cd usage-bar
./build.ps1          # native build, installed to %LOCALAPPDATA%\Programs\UsageBar
tools/publish.ps1    # the release zip and installer, self-tested, in dist\
```

## What it reads, and what it never does

The Windows release is read-only. Here are the files and services it reads:

| It reads | Why |
|---|---|
| `~\.claude\.credentials.json` | the Claude Code login token, to ask Anthropic for your usage |
| `~\.codex\auth.json` | the Codex login token, to ask OpenAI for your usage |
| `GET api.anthropic.com/api/oauth/usage` | Claude limits |
| `GET chatgpt.com/backend-api/wham/usage` | Codex limits |
| `GET api.github.com/repos/HusseinShukri/usage-bar/releases/latest` | once a day, without any login: is a newer version out? |

- Tokens are used only for the two usage requests. They are never written to disk, logged, or sent anywhere else.
- It never changes anything on your accounts and never spends credits.
- The daily look for a newer version sends nothing about you or your usage. When one is out, the settings window shows a "Get <version>" button that opens the release page; nothing is downloaded or installed by itself.
- It asks every 5 minutes by default (1 to 30 is selectable) and backs off when a service says it is being asked too often.
- Its own files live in `%LOCALAPPDATA%\UsageBar`: `settings.json`, `cache.json` (last numbers) and `history.json` (for the forecast).

## If something goes wrong

[Report a bug or suggest a feature](https://github.com/HusseinShukri/usage-bar/issues/new/choose). For problems using the bar with a keyboard or assistive software, see [Accessibility](ACCESSIBILITY.md). If private data could be exposed, [report it privately](SECURITY.md) instead.

Unexpected errors are written to `%LOCALAPPDATA%\UsageBar\crash.log` with the time, app version, error message and stack trace. A failed paint or timer tick is logged without closing the bar. If you report a problem, review the log for personal file paths before sharing the relevant entry. Never attach your CLI login files.

## Resource use

Measured on the native release build with a fixed scripted run on a separate Windows desktop (open and close the bar three times, open the settings window, use both tabs, close everything), four runs, with the settings preview at its tallest:

| State | Working set (resident RAM) | Private commit | CPU |
|---|---|---|---|
| Idle | 1 MB | 5 MB | almost none |
| After opening and closing three times | about 8 MB | about 7.5 MB | 115 to 240 ms per open and close |
| Settings window open | about 40 MB | about 19 MB | almost none while untouched |
| Idle again, 12 s after closing everything | about 3 MB | about 9 MB | almost none |

The highest memory in use at any moment of a run was about 57 MB. "Almost none" is 0 to 47 ms of CPU over 8 to 10 seconds; Windows counts CPU time in steps of about 16 ms.

Every change to drawing, timers or windows is measured before and after.

## How it is built

- The Windows app uses C# on .NET 10, compiled to native code (NativeAOT), with a plain Win32 layered window and GDI+. No UI framework, which is what keeps it small.
- `src/UsageBar.Core` holds everything that can be tested without a window: parsing, limit detection, layout maths, docking and the drop physics. `tests/` has 204 unit tests for it (`dotnet test`).
- `src/UsageBar` is the window, the painter and the settings window.
- Looks are checked from offscreen renders (`--snapshot`, `--record`, `--record-throw`) and behaviour on a separate Windows desktop, so tests never touch the real mouse or keyboard.

## Known limits

- One bar, on one monitor at a time. To move it to another monitor, choose Position > Any screen in the settings, then carry or throw the drop across; with the default, This screen, the drop bounces off every edge of its monitor. An auto-hiding taskbar is only noticed on the main monitor.
- Two providers. A third needs a layout change.
- A model limit that a service renames shows up as a new limit.
- It tells you when a newer version is out but does not update itself: download the new installer and run it over the old one.
- The exe and installer are unsigned.
- The [release check](.github/workflows/release-check.yml) tests the zip and installer on fresh Windows Server 2022, Windows Server 2025 and Windows 11 on ARM runners, including upgrades when a previous installer exists. Multi-monitor testing covered two side-by-side monitors at the same scaling. Mixed scaling and Windows 10 have not been tested.

## Licence

[MIT](LICENSE). Use it, change it and share it freely; keep the copyright notice. The licence covers this project's code, not the Claude or Codex names and marks, which belong to Anthropic and OpenAI.

`tools/publish.ps1` includes `LICENSE.txt` with the project licence and notices for bundled .NET components in both packages.

Claude is a trademark of Anthropic and Codex of OpenAI. This project is independent of both and is not endorsed by either; the marks in the bar are drawn in the style of their logos only so each service is recognised at a glance.
