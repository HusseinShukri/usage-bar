#!/bin/sh
# Per-user install only; no launch, sudo, autostart, account edits or replacement.
set -eu
umask 077
fail() { printf '%s\n' "$*" >&2; exit 1; }
case ${HOME:-} in /*) ;; *) fail 'HOME must be an absolute directory.' ;; esac
[ "$HOME" != / ] || fail 'Refusing HOME=/.'
cr=$(printf '\r')
case "$HOME" in *'
'*|*"$cr"*) fail 'HOME must not contain line breaks.' ;; esac
here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd -P)
opt="$HOME/.local/opt/usagebar"
bin="$HOME/.local/bin/usagebar"
case ${XDG_DATA_HOME:-} in /*) data=$XDG_DATA_HOME ;; *) data="$HOME/.local/share" ;; esac
case "$data" in *'
'*|*"$cr"*) fail 'XDG_DATA_HOME must not contain line breaks.' ;; esac
menu="$data/applications/usagebar.desktop"
window="$data/applications/usagebar-window.desktop"
icon="$data/icons/hicolor/256x256/apps/usagebar.png"

# A self-contained publish must be complete before any destination is touched.
[ -d "$here/app" ] && [ ! -L "$here/app" ] || fail 'Missing app/ beside install.sh; unpack the whole Linux archive.'
for file in UsageBar UsageBar.dll UsageBar.deps.json UsageBar.runtimeconfig.json libhostfxr.so libhostpolicy.so libcoreclr.so; do
    [ -s "$here/app/$file" ] && [ -f "$here/app/$file" ] && [ ! -L "$here/app/$file" ] || fail "Incomplete package: app/$file is missing or not a regular file."
done
[ ! -e "$here/app/.usagebar-install" ] && [ ! -L "$here/app/.usagebar-install" ] || fail 'Package contains a reserved installer receipt.'
for target in "$opt" "$bin" "$menu" "$window"; do
    [ ! -e "$target" ] && [ ! -L "$target" ] || fail "Refusing to replace existing target: $target. Review it first; see UNIX-SETUP.md."
done
if [ -f "$here/usagebar.png" ]; then
    [ ! -e "$icon" ] && [ ! -L "$icon" ] || fail "Refusing to replace existing target: $icon"
fi
if command -v pgrep >/dev/null 2>&1 && pgrep -u "$(id -u)" -x UsageBar >/dev/null 2>&1; then
    fail 'Usage Bar is running for this user. Quit Usage Bar from its menu first.'
fi

stage=''; made_opt=false; made_bin=false; made_menu=false; made_window=false; made_icon=false
cleanup() {
    code=$?
    trap - 0 HUP INT TERM
    if [ "$code" -ne 0 ]; then
        [ "$made_icon" = false ] || rm -f "$icon"
        [ "$made_window" = false ] || rm -f "$window"
        [ "$made_menu" = false ] || rm -f "$menu"
        [ "$made_bin" = false ] || rm -f "$bin"
        [ "$made_opt" = false ] || rm -rf "$opt"
    fi
    [ -z "$stage" ] || rm -rf "$stage"
    exit "$code"
}
trap cleanup 0
trap 'exit 1' HUP INT TERM
mkdir -p "$HOME/.local/opt" "$HOME/.local/bin" "$data/applications" "$data/icons/hicolor/256x256/apps"
# Linux Environment.ProcessPath resolves aliases through /proc/self/exe.
# Keep lexical targets for ownership/link checks, but make Exec match that path.
physical_opt=$(CDPATH= cd -P -- "$HOME/.local/opt" && pwd -P)
stage=$(mktemp -d "$HOME/.local/opt/.usagebar-install.XXXXXXXX")
cp -pR "$here/app/." "$stage/"
chmod u+x "$stage/UsageBar"
receipt="$stage/.usagebar-install"
mkdir "$receipt"
printf '%s\n' 'usagebar-per-user-linux-v1' > "$receipt/owner"
# Desktop Entry Exec has two escaping layers; do not interpret $, backticks or % as shell/field codes.
exec_path=$(printf '%s' "$physical_opt/usagebar/UsageBar" | sed 's/\\/\\\\\\\\/g; s/["`$]/\\\\&/g; s/%/%%/g')
cat > "$receipt/usagebar.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Usage Bar
Comment=Claude and Codex usage on the screen edge
Exec="$exec_path"
Icon=usagebar
Terminal=false
Categories=Utility;
EOF
cat > "$receipt/usagebar-window.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Usage Bar (window)
Comment=Ordinary window; still requires X11 or XWayland and a working DISPLAY
Exec="$exec_path" --window
Icon=usagebar
Terminal=false
Categories=Utility;
EOF
# Exact reference for the optional entry written by Settings > Start at login.
cat > "$receipt/autostart.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Usage Bar
Comment=Claude and Codex usage on the screen edge
Exec="$exec_path"
Icon=usagebar
Terminal=false
X-GNOME-Autostart-enabled=true
EOF
if [ -f "$here/usagebar.png" ]; then cp -p "$here/usagebar.png" "$receipt/usagebar.png"; fi
# mkdir/ln and noclobber reserve new targets; never use rm-before-copy, ln -f or cp over a pre-existing target.
mkdir "$opt" || fail "Cannot reserve install target: $opt"
made_opt=true
cp -pR "$stage/." "$opt/"
# GNU Linux ln -T refuses a directory that arrived after the preflight check.
ln -sT "$opt/UsageBar" "$bin"
made_bin=true
(set -C; : > "$menu") || fail "Cannot reserve menu entry: $menu"
made_menu=true
cat "$receipt/usagebar.desktop" > "$menu"
chmod 644 "$menu"
(set -C; : > "$window") || fail "Cannot reserve window entry: $window"
made_window=true
cat "$receipt/usagebar-window.desktop" > "$window"
chmod 644 "$window"
if [ -f "$receipt/usagebar.png" ]; then
    (set -C; : > "$icon") || fail "Cannot reserve icon: $icon"
    made_icon=true
    cat "$receipt/usagebar.png" > "$icon"
    chmod 644 "$icon"
fi
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$data/applications" >/dev/null 2>&1 || true
printf 'Installed: %s\n' "$opt"
printf 'Not started. In your graphical session, use the applications menu or: "%s"\n' "$opt/UsageBar"
printf '%s\n' 'Self-contained .NET runtime included; system desktop libraries and X11/XWayland DISPLAY are still required. See UNIX-SETUP.md.'
