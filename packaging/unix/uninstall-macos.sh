#!/bin/sh
# Remove only this installer's receipt-bearing bundle; keep settings/account data.
set -eu
fail() { printf '%s\n' "$*" >&2; exit 1; }
case ${HOME:-} in /*) ;; *) fail 'HOME must be an absolute directory.' ;; esac
[ "$HOME" != / ] || fail 'Refusing HOME=/.'
app="$HOME/Applications/UsageBar.app"
receipt="$app/.usagebar-install"
if [ ! -e "$app" ] && [ ! -L "$app" ]; then
    printf '%s\n' 'No installed bundle found. Other files left untouched (ownership cannot be established).'
    exit 0
fi
[ -d "$app" ] && [ ! -L "$app" ] && [ -d "$receipt" ] && [ ! -L "$receipt" ] &&
    [ -f "$receipt/owner" ] && [ ! -L "$receipt/owner" ] &&
    [ "$(cat "$receipt/owner")" = usagebar-per-user-macos-v1 ] || fail "Refusing to remove unrecognized target: $app. See UNIX-SETUP.md."
if command -v pgrep >/dev/null 2>&1 && pgrep -u "$(id -u)" -x UsageBar >/dev/null 2>&1; then
    fail 'Usage Bar is running for this user. Quit Usage Bar from its menu first.'
fi
agent="$HOME/Library/LaunchAgents/io.github.husseinshukri.usagebar.plist"
if [ -e "$agent" ] || [ -L "$agent" ]; then
    if [ -f "$receipt/autostart.plist" ] && [ ! -L "$receipt/autostart.plist" ] &&
        [ -f "$agent" ] && [ ! -L "$agent" ] && cmp -s "$receipt/autostart.plist" "$agent"; then
        rm -f "$agent"
    else
        printf 'Kept changed or unrelated login entry: %s\n' "$agent"
    fi
fi
rm -rf "$app"
printf 'Usage Bar removed. Settings and usage data kept in: %s/Library/Application Support/UsageBar\n' "$HOME"
printf '%s\n' 'Any USAGEBAR_DIR override and Claude/Codex files were left untouched. No launchctl changes were made.'
