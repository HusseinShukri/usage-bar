#!/bin/sh
# Remove only a receipt-bearing per-user installation; never delete settings/account data.
set -eu
fail() { printf '%s\n' "$*" >&2; exit 1; }
case ${HOME:-} in /*) ;; *) fail 'HOME must be an absolute directory.' ;; esac
[ "$HOME" != / ] || fail 'Refusing HOME=/.'
opt="$HOME/.local/opt/usagebar"
case ${XDG_DATA_HOME:-} in /*) data=$XDG_DATA_HOME ;; *) data="$HOME/.local/share" ;; esac
case ${XDG_CONFIG_HOME:-} in /*) config=$XDG_CONFIG_HOME ;; *) config="$HOME/.config" ;; esac
receipt="$opt/.usagebar-install"
if [ ! -e "$opt" ] && [ ! -L "$opt" ]; then
    printf '%s\n' 'No installed program found. Other files left untouched (ownership cannot be established).'
    exit 0
fi
[ -d "$opt" ] && [ ! -L "$opt" ] && [ -d "$receipt" ] && [ ! -L "$receipt" ] &&
    [ -f "$receipt/owner" ] && [ ! -L "$receipt/owner" ] &&
    [ "$(cat "$receipt/owner")" = usagebar-per-user-linux-v1 ] || fail "Refusing to remove unrecognized target: $opt. See UNIX-SETUP.md."
if command -v pgrep >/dev/null 2>&1 && pgrep -u "$(id -u)" -x UsageBar >/dev/null 2>&1; then
    fail 'Usage Bar is running for this user. Quit Usage Bar from its menu first.'
fi
# Modified, replaced or unrelated integrations stay, including symlinks.
remove_matching() {
    expected=$1; target=$2
    if [ -e "$target" ] || [ -L "$target" ]; then
        if [ -f "$expected" ] && [ ! -L "$expected" ] && [ -f "$target" ] && [ ! -L "$target" ] && cmp -s "$expected" "$target"; then
            rm -f "$target"
        else
            printf 'Kept changed or unrelated file: %s\n' "$target"
        fi
    fi
}
remove_matching "$receipt/usagebar.desktop" "$data/applications/usagebar.desktop"
remove_matching "$receipt/usagebar-window.desktop" "$data/applications/usagebar-window.desktop"
remove_matching "$receipt/usagebar.png" "$data/icons/hicolor/256x256/apps/usagebar.png"
remove_matching "$receipt/autostart.desktop" "$config/autostart/usagebar.desktop"
bin="$HOME/.local/bin/usagebar"
if [ -L "$bin" ] && [ "$(readlink "$bin")" = "$opt/UsageBar" ]; then
    rm -f "$bin"
elif [ -e "$bin" ] || [ -L "$bin" ]; then
    printf 'Kept changed or unrelated command: %s\n' "$bin"
fi
rm -rf "$opt"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$data/applications" >/dev/null 2>&1 || true
printf 'Usage Bar removed. Settings and usage data kept in: %s/UsageBar\n' "$config"
printf '%s\n' 'Any USAGEBAR_DIR override and Claude/Codex files were left untouched.'
