# Usage Bar for macOS and Linux — owner-test guide

This build carries the Windows-style liquid bar, **Look / Behavior Settings window with a live preview**, quick menu,
tray/menu-bar rings, and pull-off / throw / redock interactions. The platform limits below still apply. These are operating
instructions, **not a claim of native macOS/Linux acceptance**: permissions, focus, tray integration, monitor scaling,
fullscreen detection and Gatekeeper behavior need checking on the actual target desktop.

## Choose the matching archive

The four archives are separate, self-contained .NET builds; do not combine their contents. No separate .NET SDK/runtime is
needed, but Linux system libraries and a graphical display server are not bundled.

| Computer | Archive suffix | Check on the target |
| --- | --- | --- |
| Apple silicon Mac (M-series), macOS 12+ deployment target | `osx-arm64.zip` | `uname -m` normally reports `arm64` |
| Intel Mac, macOS 12+ deployment target | `osx-x64.zip` | `uname -m` reports `x86_64` |
| 64-bit Intel/AMD Linux, glibc desktop | `linux-x64.tar.gz` | `uname -m` reports `x86_64` |
| 64-bit ARM Linux, glibc desktop | `linux-arm64.tar.gz` | `uname -m` reports `aarch64` or `arm64` |

The macOS version is the bundle's deployment target, not a native test result. There is no 32-bit, musl/Alpine, universal Mac
or native Wayland package promised here. Use the matching native architecture; a translated terminal on Apple silicon can
report `x86_64`, so also check **About This Mac**. If a `.sha256` file accompanies your archive, check it before extraction
(`shasum -a 256 -c <exact-file>.sha256` on macOS; `sha256sum -c <exact-file>.sha256` on Linux). A matching digest is an integrity
check, not evidence of publisher identity, Apple signing or notarization.

## Install for this user

First quit any running Usage Bar using **Quit Usage Bar** (not **Hide bar**). Unpack **one** matching archive into its own
folder, open Terminal in that folder, inspect `install.sh`, then run:

```sh
sh install.sh
```

No `sudo` is needed. Installation does **not** launch the app, enable start-at-login, install dependencies, run Codex/Claude,
or edit their settings. Keep the unpacked `uninstall.sh` and this guide. The installer checks for the apphost, managed files
and bundled .NET host/runtime libraries before writing; that check cannot prove native dependency resolution or OS support.
Do not run install/uninstall scripts concurrently.

**Existing target? Stop and review it.** These scripts refuse to replace an existing program directory, command, menu entry
or icon, including a dangling symlink. They do not silently upgrade even a recognized install. To update a receipt-bearing
installation, turn off **Start at login** if enabled, quit it, run its matching `uninstall.sh`, then run the new installer.
Settings and usage data are retained. A manually copied bundle or an older installation without `.usagebar-install/owner`
is deliberately not deleted by the new uninstaller: inspect the named target and move only the confirmed old Usage Bar
program/integrations to a separate backup yourself. Do not erase an unrelated target to make the install pass. Do not put
personal files in the managed program directory; uninstall removes that receipt-bearing directory.

### macOS: copy, then normal Apple review

The installer copies `UsageBar.app` to `~/Applications/UsageBar.app` using metadata-preserving copy options. It does not clear
quarantine, disable Gatekeeper, alter trust settings, or grant permissions. No signing/notarization status is asserted by this
guide. In Finder, open **Home → Applications → UsageBar.app** when ready. The app is configured not to show a Dock icon;
look for its menu-bar icon and edge bar, subject to the native checks above.

If macOS blocks opening, read its reason first and verify the archive/source and architecture. Only if **you choose to trust
this specific copy and accept the risk**, use the normal Apple per-app review offered by your macOS version: after an opening
attempt, **System Settings → Privacy & Security → Open Anyway**, or Finder's **Control-click → Open** if that review is
available. Read and accept only that app's prompt yourself. A damaged, revoked or malware warning is not proof that this is
just quarantine; stop and obtain a trustworthy replacement rather than forcing it open. If organizational policy blocks the
app, stop and contact the administrator. Do not remove quarantine attributes or disable security protections as a workaround.
Native Gatekeeper, permission prompts and focus behavior were not verified here.

macOS can run a downloaded copy from a temporary read-only folder ("App Translocation") until that copy is moved in Finder.
The bar works from there, but the temporary path is gone after a restart, so **Start at login** and **Copy Claude
status-line setup** name the installed copy instead: `~/Applications/UsageBar.app`, then `/Applications/UsageBar.app`. If
neither exists (the app was opened from the unpacked folder without installing), the Claude setup entry is greyed out and
Start at login stays off: run `sh install.sh`, then open the installed copy. This was not verified on a Mac.

### Linux: X11 or XWayland desktop

Extract the exact chosen filename, then enter its extracted folder (replace `<version>` and choose only one architecture):

```sh
# Intel/AMD x64:
tar -xzf usagebar-<version>-linux-x64.tar.gz
cd usagebar-<version>-linux-x64
# ARM64 instead: use linux-arm64 in both names above.
sh install.sh
```

The program goes in `~/.local/opt/usagebar`; the command is `~/.local/bin/usagebar`. The applications menu gets **Usage Bar**
and **Usage Bar (window)**. Menu entries/icons go beneath an absolute `XDG_DATA_HOME`, or `~/.local/share` by default.
Relative XDG values are ignored. Start **Usage Bar** from that menu or run:

```sh
"$HOME/.local/opt/usagebar/UsageBar"
```

Run it from your logged-in graphical session, not a display-less SSH shell. **Avalonia 12.2.0 in this build uses X11/XWayland
on Linux**: both normal mode and `--window` require a working X server / `DISPLAY`. A Wayland session must provide XWayland;
`WAYLAND_DISPLAY` alone is not sufficient. `--window` changes decoration/placement, not the backend, and cannot fix a missing
X server. Transparent edge mode also needs a compositor and a window manager that permits placement/topmost windows.

Self-contained .NET does not include native desktop libraries. Typical requirements include libX11, libICE, libSM, fontconfig,
and the window manager's X extensions/graphics stack. The installer does not completely validate native dependencies; an
`ldconfig` cache entry alone does not prove the correct CPU library loads. On the target, inspect the loader error and, for an archive you
trust, run `ldd "$HOME/.local/opt/usagebar/UsageBar"` and `ldd "$HOME/.local/opt/usagebar/libSkiaSharp.so"` for missing libraries;
these do not list every library loaded later. Use your distribution's supported packages/admin policy rather than copying
random `.so` files or installing a second .NET runtime to repair an incomplete archive.

The tray needs a host (often present in KDE; GNOME may need an administrator-approved AppIndicator/KStatusNotifier extension).
No tray is required to reach Settings: right-click the bar. Actual tray rendering/menu behavior is not verified here.

## Use the bar, Settings and preview

- Hover to expand; move away to close after the grace period. Drag along the current edge to slide it.
- Pull clearly into the screen to detach it as a glossy drop. Carry or throw the drop toward a free edge to splash/redock;
  release beside an edge to merge without a throw. Click a resting drop to send it to the nearest free edge. Right-click
  the drop for the same quick menu. Position choices below can restrict detaching or crossing monitors.
- Click the **gear** on the expanded bar, or **Settings…** in its right-click quick menu or tray/menu-bar menu. This opens the
  full Windows-style settings panel, not a substitute menu. **Esc** or losing focus closes it; changes apply live and are
  saved when a drag or the panel finishes. The preview size adapts to available screen space.
- In the **live preview**, drag the bar to an edge, its size dot to resize, text around a gauge to change its placement,
  or a gauge to reorder providers. Click a ring to choose its color. Remove a provider with its small **×**, and restore it
  with **+ Claude / + Codex**; the last enabled provider is kept.
- **Look:** Text (**Names + % / % only / None**), Rings show (**Remaining / Used**), Colors (**Standard / Color-blind safe /
  Mono**), Size, Opacity, Bar outline and its color, and each provider's reported limit rings and ring colors. Limits appear
  when the feed reports them; an absent limit is not a zero reading.
- **Behavior:** When idle (**Open / Gauges / Slim / Slim + click**); Refresh every (**1 / 5 / 15 / 30 min**); Position
  (**Any screen / This screen / Keep edge / Fixed**); **Keep on top**, **Low warning**, **Auto-hide** (hide in fullscreen),
  **Start at login**; Open and close (**Calm / Quick / Instant**); **Refresh now** and **Reset position**. Reset position
  means the main monitor's right edge, centered; it does not reset provider usage.
- **Any screen** permits carrying/throwing across adjoining monitors; **This screen** permits drops but confines them to the
  current monitor; **Keep edge** allows sliding without detaching; **Fixed** locks position. An edge reserved by the Dock or
  a Linux panel is avoided only when it actually reduces the reported work area (not necessarily when it auto-hides).
- The **refresh icon**, **Refresh now**, or a double-click on the bar requests a refresh. The quick menu also holds Codex,
  Claude setup, Hide/Show and Quit. Tray rings summarize the enabled providers when a tray host is available.
- An available-update **Get <version>** pill in Settings opens the release page; it does not install an update. A version
  notice does not establish availability of a matching macOS/Linux asset; check architecture/platform before downloading.
- **Lost or hidden bar, no tray?** Start the same installed Usage Bar again, with the same data directory. The second start
  requests the existing instance to show/open instead of creating another instance; allow a couple of seconds. If fullscreen
  auto-hide is active, first leave fullscreen. For a floating drop, click it to redock or use **Settings → Behavior → Reset
  position**. In **Slim + click**, clicking shows/hides details. Closing an ordinary window hides it; use **Quit Usage Bar**
  to stop the process. To switch to `--window` or `--demo`, quit the current instance first.

**Start at login is opt-in.** It writes only this app's entry: `~/Library/LaunchAgents/io.github.husseinshukri.usagebar.plist`
on macOS, or `${XDG_CONFIG_HOME:-$HOME/.config}/autostart/usagebar.desktop` on Linux (only an absolute XDG path counts). Inspect
any same-named existing entry before enabling it: the toggle leaves an unrelated, modified or linked entry alone. Installation does not enable it; actual login startup is unverified here.

### Fullscreen is not maximize

**Behavior → Auto-hide** is the hide-in-fullscreen setting. Its intended scope is an active fullscreen app on the **same
screen as the bar**, not every monitor. An ordinary maximized window fits the work area, leaving panels/menu bars visible;
that is not fullscreen. Use an app's actual fullscreen action when testing. The bar should return after fullscreen ends;
the tray/menu-bar icon remains subject to normal desktop behavior.

- **macOS:** detection relies on the window information the OS permits the app to observe. A fullscreen Space also controls
  which windows macOS displays independently of this setting. Space transitions and any required permissions must be tested
  on the Mac; do not grant permissions or change security settings merely because this guide mentions detection.
- **X11:** detection depends on the window manager's active-window, fullscreen state and same-screen geometry reporting.
- **Wayland/XWayland:** X11 visibility is limited to what XWayland exposes. A native Wayland app's fullscreen/focus state may
  be invisible; this build does not promise automatic hiding for all Wayland apps. Use **Hide bar**, leave fullscreen, or
  disable Auto-hide as appropriate. There is no universal native Wayland claim.

To check what the detector sees without starting the bar or changing any setting, run the installed executable with `--fullscreen-probe --seconds 10` from Terminal and switch to a fullscreen app. It prints only a time, hide/show decision and reason, not window titles or process identifiers. On a multi-monitor X11 desktop specify the bar monitor as `--fullscreen-probe x,y,width,height --seconds 10` in X root pixels; on macOS use Quartz points. An unknown result keeps the bar visible. On macOS a zoomed window that covers the entire display with the menu bar and Dock hidden can look fullscreen to this geometry check.

## Try sample data without connecting a provider

Use a separate data directory so demo settings do not replace normal settings. A graphical session and the same Linux display
requirements still apply. Quit that demo with its menu afterwards.

```sh
# macOS:
USAGEBAR_DIR="$HOME/Library/Application Support/UsageBar-demo" "$HOME/Applications/UsageBar.app/Contents/MacOS/UsageBar" --demo
# Linux:
USAGEBAR_DIR="$HOME/.cache/UsageBar-demo" "$HOME/.local/opt/usagebar/UsageBar" --demo
```

`--demo` uses sample readings, does not connect to Codex and does not change Start at login. In normal mode `USAGEBAR_DIR` redirects data, not OS login entries.

## Connect Claude Code

Usage Bar reads Claude's limits from Claude Code's [status line](https://code.claude.com/docs/en/statusline). It never
reads Claude's login and never edits Claude's settings; you add one line yourself.

1. In the bar's menu choose **Copy Claude status-line setup**. It copies a `statusLine` field with this app's own path and the
   folder the bar reads (`--dir '…'`), so the two always meet even if Claude Code runs with different settings than the bar.
2. Open `~/.claude/settings.json` and paste it as a field of the top-level object (add a comma after the field before it).
   If you have no custom status line, that is all.

**Already have a status line?** Keep it, and let both programs read the same input. Make a script, for example
`~/.claude/statusline-with-usagebar.sh`:

```sh
#!/bin/bash
tee >('/path/to/UsageBar' --claude-statusline --dir '/path/to/data' >/dev/null 2>&1; cat >/dev/null) | "$HOME/.claude/my-existing-line.sh"
```

Use the program and `--dir` paths from the copied setup and your old command on the right, make the script executable
(`chmod +x`) and point `statusLine.command` at it. Keep the trailing `; cat >/dev/null`: it drains the capture branch
if Usage Bar exits early or cannot start, so `tee` can still deliver the complete input to your existing renderer. This
uses Bash process substitution and works without GNU-only `tee` options (including macOS's `tee`).

Claude Code sends its limits after it has talked to the service in a session. Until then the bar says **Waiting for
usage**, not zero. Only the capture time, the percentages and the reset times are kept, in
`~/Library/Application Support/UsageBar/claude-usage.json` (macOS) or `~/.config/UsageBar/claude-usage.json` (Linux).

## Connect Codex

In the bar's menu open **Codex** and choose one of the listed `codex` programs, or **Choose the codex file…** and pick it
(for example `/opt/homebrew/bin/codex`, `/usr/local/bin/codex`, `~/.local/bin/codex`, or `~/.nvm/versions/node/<v>/bin/codex`).
Find yours with `command -v codex` in a terminal. The bar then asks the Codex app server for the account's limits (no chat, no
model turn, no token refresh), and the process exits.

Codex is read only when you ask: **Refresh now**, double-click, the refresh icon, or connecting it. To have it read on every
refresh too, turn on **Codex > Read automatically**. If a run leaves a process behind that the bar cannot confirm is gone, the bar
shows **Feed unavailable** and turns automatic reading off again. Please check once after a refresh that nothing is left:
`ps -ef | grep -i codex` should list only the grep itself (and any Codex you are using yourself). **Not signed in** means Codex itself says so:
run `codex login`. **Feed unavailable** means the program did not answer as expected (an API-key sign-in has no limits to
show).

## If something goes wrong

- **Cannot open on macOS:** use the per-app Apple review section above only if you choose and accept the risk. Stop on
  malware/revocation, a damaged copy, or organizational-policy blocks. There is no security-bypass command in these scripts.
- **Copy Claude status-line setup is greyed out, or Start at login will not switch on (macOS):** the bar is running from a
  temporary folder and found no installed copy. Quit it, run `sh install.sh` and open `~/Applications/UsageBar.app`.
- **Black rectangle / bad edge placement:** after quitting Usage Bar, try **Usage Bar (window)** on Linux, or run the installed
  executable with `--window` on macOS/Linux. This is an ordinary-window fallback for transparency/placement problems only.
  On Linux it still requires X11/XWayland, `DISPLAY` and native libraries; it is not a headless or native Wayland mode.
- **No display / cannot connect to X server:** return to a working local graphical X11/XWayland session. Merely setting a
  made-up `DISPLAY` does not supply a server. A console-only Linux machine cannot run this UI, including `--window`.
- **Executable format / wrong CPU:** use the architecture table; re-extract the complete matching archive. If the installer
  reports missing bundled runtime files, do not mix architectures or point it at a managed DLL alone.
- **Hidden or misplaced bar:** start the same install again, leave fullscreen if necessary, then use **Reset position**.
  If only the tray is missing, use the bar's right-click menu. Switching startup flags requires quitting first.
- **Settings closes immediately or won't stay above the bar:** record the OS, desktop/window manager and steps; native focus,
  permission and always-on-top behavior is not established by a successful file copy or a headless test.
- **Errors:** inspect `crash.log` in the data directory below. Record architecture, OS version, X11 versus XWayland, monitor
  scaling, and normal versus `--window` mode. Review logs for personal paths before sharing; do not share credentials or a
  full account-settings file. An absent log does not prove native startup succeeded.

## Files kept and uninstall

Data locations (unless `USAGEBAR_DIR` overrides them):

- macOS: `~/Library/Application Support/UsageBar/`.
- Linux: `UsageBar/` under an absolute `XDG_CONFIG_HOME`, otherwise `~/.config/UsageBar/`.
- `settings.json` holds Look/Behavior/position; `desktop.json` holds the connected Codex path and automatic-read choice;
  `claude-usage.json` holds the captured usage; `crash.log` is diagnostic output. Do not move these while the app runs.

Turn off **Start at login** if you enabled it, **Quit Usage Bar**, then in the unpacked folder run:

```sh
sh uninstall.sh
```

Use the same user/HOME and, on Linux, the same `XDG_DATA_HOME` / `XDG_CONFIG_HOME` environment used at install/run. The script
removes only a program directory carrying its `.usagebar-install/owner` receipt. It removes the generated menu/icon files
and login entry only when their content still matches its receipt, and the Linux command only when it is the symlink to
that install's executable. Changed/unrelated files and symlinks are kept and reported for your review. If the program is
already absent, it leaves all other paths untouched rather than guessing ownership. No `launchctl` operations are performed;
removing a plist is not a claim that an already loaded login job has been unloaded. Disabling Start at login before quitting
and checking the next login are the owner-side checks.

Settings, cached usage, any `USAGEBAR_DIR` data and Claude/Codex account/settings files are **not** deleted. If you added the
Claude `statusLine` field, remove or adjust that field yourself so it no longer calls the removed executable; preserve any
other status line. Deleting personal settings is a separate choice, not part of these uninstallers. Review any retained
changed menu/login entry before removing it manually.

## Native checks still needed

On each actual target architecture/desktop, check normal launch/Apple review, Settings via gear and both menus, preview
editing, hover/drop/throw/redock, recovery by second start, same-screen fullscreen versus maximize and another monitor,
tray visibility/focus, monitor scaling, optional login startup, and window fallback with a real X server. No native result
for those behaviors is inferred from shell syntax, synthetic fixture install/uninstall, or Windows headless rendering.
