#!/bin/sh
# Per-user copy only. Leave macOS trust/quarantine and launch decisions to the owner.
set -eu
umask 077
fail() { printf '%s\n' "$*" >&2; exit 1; }
case ${HOME:-} in /*) ;; *) fail 'HOME must be an absolute directory.' ;; esac
[ "$HOME" != / ] || fail 'Refusing HOME=/.'
cr=$(printf '\r')
case "$HOME" in *'
'*|*"$cr"*) fail 'HOME must not contain line breaks.' ;; esac
here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd -P)
dest="$HOME/Applications"
app="$dest/UsageBar.app"
source="$here/UsageBar.app"
[ -d "$source" ] && [ ! -L "$source" ] && [ -s "$source/Contents/Info.plist" ] || fail 'Missing UsageBar.app beside install.sh; unpack the whole macOS archive.'
for file in UsageBar UsageBar.dll UsageBar.deps.json UsageBar.runtimeconfig.json libhostfxr.dylib libhostpolicy.dylib libcoreclr.dylib; do
    [ -s "$source/Contents/MacOS/$file" ] && [ -f "$source/Contents/MacOS/$file" ] && [ ! -L "$source/Contents/MacOS/$file" ] || fail "Incomplete package: Contents/MacOS/$file is missing or not a regular file."
done
[ ! -e "$source/.usagebar-install" ] && [ ! -L "$source/.usagebar-install" ] || fail 'Package contains a reserved installer receipt.'
[ ! -e "$app" ] && [ ! -L "$app" ] || fail "Refusing to replace existing target: $app. Review it first; see UNIX-SETUP.md."
if command -v pgrep >/dev/null 2>&1 && pgrep -u "$(id -u)" -x UsageBar >/dev/null 2>&1; then
    fail 'Usage Bar is running for this user. Quit Usage Bar from its menu first.'
fi
stage=''; made_app=false
cleanup() {
    code=$?
    trap - 0 HUP INT TERM
    if [ "$code" -ne 0 ] && [ "$made_app" = true ]; then rm -rf "$app"; fi
    [ -z "$stage" ] || rm -rf "$stage"
    exit "$code"
}
trap cleanup 0
trap 'exit 1' HUP INT TERM
mkdir -p "$dest"
stage=$(mktemp -d "$dest/.usagebar-install.XXXXXXXX")
# macOS cp copies extended attributes by default; do not opt out of them or clear quarantine.
cp -pR "$source" "$stage/"
chmod u+x "$stage/UsageBar.app/Contents/MacOS/UsageBar"
receipt="$stage/UsageBar.app/.usagebar-install"
mkdir "$receipt"
printf '%s\n' 'usagebar-per-user-macos-v1' > "$receipt/owner"
xml_path=$(printf '%s' "$app/Contents/MacOS/UsageBar" | sed 's/&/\&amp;/g; s/</\&lt;/g; s/>/\&gt;/g; s/"/\&quot;/g; s/'"'"'/\&apos;/g')
# Reference only: installing does not create or load a LaunchAgent.
cat > "$receipt/autostart.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key>
  <string>io.github.husseinshukri.usagebar</string>
  <key>ProgramArguments</key>
  <array>
    <string>$xml_path</string>
  </array>
  <key>RunAtLoad</key>
  <true/>
  <key>ProcessType</key>
  <string>Interactive</string>
  <key>LimitLoadToSessionType</key>
  <string>Aqua</string>
</dict>
</plist>
EOF
mkdir "$app" || fail "Cannot reserve install target: $app"
made_app=true
cp -pR "$stage/UsageBar.app/." "$app/"
printf 'Installed: %s\n' "$app"
printf '%s\n' 'Not started. Open UsageBar.app in Finder when ready; see UNIX-SETUP.md for normal Apple per-app review.'
printf '%s\n' 'The installer does not clear quarantine, alter macOS trust settings or enable start at login.'
