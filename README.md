# Usage Bar

[![Latest release](https://img.shields.io/github/v/release/HusseinShukri/usage-bar)](https://github.com/HusseinShukri/usage-bar/releases/latest)
[![Release check](https://github.com/HusseinShukri/usage-bar/actions/workflows/release-check.yml/badge.svg)](https://github.com/HusseinShukri/usage-bar/actions/workflows/release-check.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

A small liquid bar on the edge of your Windows screen that shows how much of your **Claude** and **Codex** usage is left, so you see a limit coming before you hit it.

![Usage Bar opening and closing on the right edge of the screen](docs/images/usage-bar.gif)

This development build reads quota reports from the CLIs you connect. Usage Bar needs no password or token. Hover to see enabled limits and their reset times; move away and the bar drains back into the edge.

> **Status: early release for Windows.** The installer and portable executable are unsigned. Usage Bar is independent of Anthropic and OpenAI. The CLI feed change described here is not in the published v0.2.2 downloads.
>
> **macOS and Linux:** This branch includes a [package build script](tools/package-unix.py) and a [setup and testing guide](packaging/unix/UNIX-SETUP.md). The port is still being tested and is not part of the Windows release.

## What you get

![The bar closed, open, as a slim edge, and with colour-blind safe colours, each with its red outline](docs/images/side-bar.png)

- **Up to three rings per provider.** Each ring shows a 5-hour, weekly or other limit reported by the service. A ring turns red below 15% remaining. Open the bar to see any other enabled limits.
- **Reset times and a Codex forecast.** The open view shows the reset times each CLI reports. Codex can warn when usage is on course to run out before a reset; it needs multiple readings from the same identified account. Claude reports have no account identifier, so they do not produce forecasts.
- **Docks on any edge, and it is fun to move.** Pull the bar off its edge and it becomes a drop of liquid under your pointer. Throw it: it flies, bounces off the taskbar edge, and splashes into the left, right or top edge, where it turns back into the bar. A gentle toss just bounces; a click on a resting drop sends it to the nearest edge.

  ![The bar pulled off as a drop, thrown, bouncing off the taskbar edge and splashing into the top edge](docs/images/throw.gif)

  ![The bar as a strip on the top edge](docs/images/top-strip.png)

- **Stays out of the way.** Pick how it rests from four pictures: always open, gauges, a slim sliver, or a sliver that opens on click. It can hide while a fullscreen app is in front.
- **Customize by dragging.** One settings window with a live preview on top and two tabs, Look and Behavior, where every choice is a picture tile. In the preview you drag the bar to another screen edge, pull the dot on its inner edge to resize it, drag the text around its gauge, drag a gauge to reorder providers, click a ring to pick its colour, and add or remove a provider right on the picture.
- **Colour-blind safe palette** (Okabe-Ito) with a broken ring and a `!` as non-colour cues, and a mono mode.
- **An outline in your colour.** A thin line runs round the bar, red at first. On the Look tab you turn it off or pick one of nine colours.
- **Light on the machine.** One 7 MB native exe. About 1 MB in use and 5 MB owned at idle, with almost no CPU while idle (measured, see [Resource use](#resource-use)).

![The settings window on its two tabs, Look and Behavior, with the live preview on top](docs/images/customize.png)

## Get it

From the [Releases](https://github.com/HusseinShukri/usage-bar/releases) page take one of:

| File | What it does |
|---|---|
| `UsageBar-<version>-win-x64.msi` | **Installer.** Installs for your user only (no administrator prompt) into `%LOCALAPPDATA%\Programs\UsageBar`, adds a Start menu shortcut and an entry under Installed apps, and starts the bar. |
| `UsageBar-<version>-win-x64.zip` | **Portable.** Unzip anywhere and run `UsageBar.exe`. |

Both hold the same single native exe: no .NET needed. Each has a `.sha256` file next to it. Windows shows a SmartScreen warning the first time ("More info", then "Run anyway"), because the files are not signed.

You need 64-bit Windows 11. To try the bar without connecting anything, run `UsageBar.exe --demo`. For real readings in this build, [connect one or both CLIs](#connect-the-usage-feeds). Buying a plan or signing in on a website alone does not connect a feed.

Right-click the bar or the tray icon for settings; a left click on the tray icon hides or shows the bar. "Start at login" is on the Behavior tab. To remove it, uninstall "Usage Bar" under Installed apps (or delete the unzipped exe). Your settings in `%LOCALAPPDATA%\UsageBar` are kept; delete that folder too if you want them gone.

**Build it yourself:** needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) and the MSVC linker (Visual Studio or Build Tools with the C++ workload).

```powershell
git clone https://github.com/HusseinShukri/usage-bar.git
cd usage-bar
./build.ps1          # native build, installed to %LOCALAPPDATA%\Programs\UsageBar
tools/publish.ps1    # the release zip and installer, self-tested, in dist\
```

## Connect the usage feeds

These examples use the **development executable**, placed in `%LOCALAPPDATA%\UsageBar-preview`. If you keep it elsewhere, substitute its full path in the commands. Do not point a Claude status line at the released v0.2.2 executable: that version does not recognize `--claude-statusline`.

**Claude Code.** Opt in through its [status line](https://code.claude.com/docs/en/statusline). The bar never edits Claude settings. If you do not use a custom status line, add this field to your Claude Code user settings (`~/.claude/settings.json`), keeping the other fields. This example is for Git Bash on Windows; change the path if you use a portable copy. The final `printf` is the text shown in the terminal; the capture helper itself is quiet.

```json
"statusLine": {
  "type": "command",
  "command": "\"$LOCALAPPDATA/UsageBar-preview/UsageBar.exe\" --claude-statusline; printf 'Claude Code'"
}
```

**Already have a status line?** Keep it. In a Git Bash wrapper, send the same stdin to both programs and let only your existing command write to the terminal:

```bash
#!/usr/bin/env bash
tee -p >("$LOCALAPPDATA/UsageBar-preview/UsageBar.exe" --claude-statusline >/dev/null 2>&1) | "$HOME/.claude/my-existing-line.sh"
```

Use your original command on the right. GNU `tee -p` still feeds it if capture fails or closes early. Point `statusLine.command` at this wrapper instead of calling your original script directly. Removing the wrapper and restoring the old command disconnects the bar.

**PowerShell instead of Git Bash:** Save the block below as `usagebar-statusline.ps1`. For a new status line, set its command to `powershell -NoProfile -File "C:/path/to/usagebar-statusline.ps1"` using your script’s full path. For an existing PowerShell status line, keep its input and output code: insert **only the `& { ... }` block** after it has read stdin into `$json`. The `&` gives capture its own variables, leaving your renderer’s variables and output alone.

```powershell
$json = [Console]::In.ReadToEnd()
& {
    try {
        $p = $null
        $s = New-Object System.Diagnostics.ProcessStartInfo
        $s.FileName = "$env:LOCALAPPDATA/UsageBar-preview/UsageBar.exe"  # or your portable candidate
        $s.Arguments = '--claude-statusline'
        $s.UseShellExecute = $false
        $s.CreateNoWindow = $true
        $s.RedirectStandardInput = $true
        $p = [System.Diagnostics.Process]::Start($s)
        $utf8 = [Text.Encoding]::UTF8.GetBytes($json)
        $p.StandardInput.BaseStream.Write($utf8, 0, $utf8.Length)
        $p.StandardInput.Close()
        if (-not $p.WaitForExit(3000)) { $p.Kill() }
    } catch { } finally { if ($null -ne $p) { $p.Dispose() } }
}
[Console]::Write('Claude Code')  # in an existing renderer, keep its own output here
```

Claude Code reports eligible five-hour, weekly and gateway spend windows after a suitable API response in the session. Without a report the bar shows **Waiting for usage**, not zero or a login error. Usage from a website or a different client does not trigger this hook. The helper keeps only the capture time, numerical limits and reset times in `%LOCALAPPDATA%\UsageBar\claude-usage.json`. There is no Claude account ID in that report: it describes the last reporting CLI session, not proof of which account is currently signed in. Gateway spend over its limit shows 0% left. If you only use Claude, start the preview executable normally after setting up the status line.

**Codex.** Point `USAGEBAR_CODEX_EXE` at the full path to the native `codex.exe` you trust (not a `.cmd` wrapper), then start the bar with that environment. For a single run in PowerShell, with no persistent setting change:

```powershell
$env:USAGEBAR_CODEX_EXE = 'C:\path\to\codex.exe'   # replace with your installed native executable
& "$env:LOCALAPPDATA/UsageBar-preview/UsageBar.exe"
```

Exit an already running bar first; a second launch will not change its environment. The bar asks the [Codex app server](https://developers.openai.com/codex/app-server) for account state without requesting token refresh, then for the ChatGPT account’s quota windows. It starts no chat or model turn. A missing path waits for setup; an invalid path or unsupported sign-in mode shows **Feed unavailable**. The process exits after each query. Default refresh is five minutes, with a minimum of one minute even for manual requests. Switch Codex off in the bar to stop these queries. No pathname search or credential-file fallback is used.

## What it reads, and what it never does

- Neither adapter opens a CLI login file, reads a keychain, or makes bearer-token usage requests. Each provider handles its own authentication. Codex account scope, when reported, is compared in memory only, so forecasts never span accounts or bar restarts.
- An explicit signed-out reply shows **Not signed in**. No quota yet shows **Waiting for usage**; a broken or unsupported source shows **Feed unavailable**. Only a reported quota can display **0% left**; percentages are rounded to whole numbers.
- At 15 minutes an old reading is marked **Last reported**. A window disappears at its reset time until the CLI confirms a new value; after an hour without a new report, no old percentages remain. Reopening the bar or rereading a file cannot refresh its timestamp.
- Settings still live in `%LOCALAPPDATA%\UsageBar`. The old `cache.json` and `history.json` are neither read nor overwritten. The unrelated daily public GitHub release check still sends no usage or account data and installs nothing.

## If something goes wrong

[Report a bug or suggest a feature](https://github.com/HusseinShukri/usage-bar/issues/new/choose). For problems using the bar with a keyboard or assistive software, see [Accessibility](ACCESSIBILITY.md). If private data could be exposed, [report it privately](SECURITY.md) instead.

Unexpected errors are written to `%LOCALAPPDATA%\UsageBar\crash.log` with the time, app version, error message and stack trace. A failed paint or timer tick is logged without closing the bar. If you report a problem, review the log for personal file paths before sharing the relevant entry. Never attach your CLI login files.

## Resource use

Measured on the published v0.2.2 native release, in demo mode (not a measurement of a CLI query), with a fixed scripted run on a separate Windows desktop (open and close the bar three times, open the settings window, use both tabs, close everything), four runs, with the settings preview at its tallest:

| State | Memory in use | Memory owned | CPU |
|---|---|---|---|
| Idle | 1 MB | 5 MB | almost none |
| After opening and closing three times | about 8 MB | about 7.5 MB | 115 to 240 ms per open and close |
| Settings window open | about 40 MB | about 19 MB | almost none while untouched |
| Idle again, 12 s after closing everything | about 3 MB | about 9 MB | almost none |

The highest memory in use at any moment of a run was about 57 MB. "Almost none" is 0 to 47 ms of CPU over 8 to 10 seconds; Windows counts CPU time in steps of about 16 ms.

Every change to drawing, timers or windows is measured before and after.

## How it is built

- C# on .NET 10, compiled to native code (NativeAOT), plain Win32 with a layered window and GDI+. No UI framework, which is what keeps it small.
- `src/UsageBar.Core` holds everything that can be tested without a window: parsing, limit detection, layout maths, docking and the drop physics. Run its unit tests with `dotnet test`.
- `src/UsageBar` is the window, the painter and the settings window.
- Looks are checked from offscreen renders (`--snapshot`, `--record`, `--record-throw`) and behaviour on a separate Windows desktop, so tests never touch the real mouse or keyboard.

## Known limits

- One bar, on one monitor at a time. To move it to another monitor, choose Position > Any screen in the settings, then carry or throw the drop across; with the default, This screen, the drop bounces off every edge of its monitor. An auto-hiding taskbar is only noticed on the main monitor.
- Two providers. A third needs a layout change.
- Only windows present in the supported CLI reports are shown. For example, the Claude status line does not supply model-specific weekly limits.
- It tells you when a newer version is out but does not update itself: download the new installer and run it over the old one.
- The exe and installer are unsigned.
- The [release check](.github/workflows/release-check.yml) tests the zip and installer on fresh Windows Server 2022, Windows Server 2025 and Windows 11 on ARM runners, including upgrades when a previous installer exists. Multi-monitor testing covered two side-by-side monitors at the same scaling. Mixed scaling and Windows 10 have not been tested.

## Licence

[MIT](LICENSE). Use it, change it and share it freely; keep the copyright notice. The licence covers this project's code, not the Claude or Codex names and marks, which belong to Anthropic and OpenAI.

`tools/publish.ps1` includes `LICENSE.txt` with the project licence and notices for bundled .NET components in both packages.

Claude is a trademark of Anthropic and Codex of OpenAI. This project is independent of both and is not endorsed by either; the marks in the bar are drawn in the style of their logos only so each service is recognised at a glance.
