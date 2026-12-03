"""Private, synthetic installer checks; never launches Usage Bar or a desktop.

python test_installers.py --scratch <owned-empty-parent> --shell <sh-or-dash> [--bash <bash>]
Only fixtures beneath --scratch are changed. Uses no third-party packages.
Bash (default: beside --shell) runs the guide's process-substitution wrapper.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

SCRIPTS = Path(__file__).resolve().parent
OPTIONS = None


def shell_path(path: Path) -> str:
    value = path.resolve().as_posix()
    if os.name == "nt" and len(value) > 2 and value[1] == ":":
        return "/" + value[0].lower() + value[2:]
    return value


def tree(path: Path) -> dict[str, str]:
    result = {}
    if not path.exists():
        return result
    for item in sorted(path.rglob("*")):
        key = item.relative_to(path).as_posix()
        if item.is_symlink():
            result[key] = "link:" + os.readlink(item)
        elif item.is_file():
            result[key] = hashlib.sha256(item.read_bytes()).hexdigest()
        elif item.is_dir():
            result[key] = "directory"
    return result


class Installers(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp(prefix="case-", dir=OPTIONS.scratch))
        self.home = self.root / "home with spaces"
        self.home.mkdir()
        self.package = self.root / "unpacked"
        self.package.mkdir()
        self.shims = self.root / "shims"
        self.shims.mkdir()
        self.calls = self.root / "forbidden-calls"
        for name in ("open", "xdg-open", "xattr", "launchctl", "codex", "claude"):
            self.shim(name, 'printf "%s\\n" "$0 $*" >> "$FIXTURE_CALLS"; exit 97')
        self.shim("pgrep", "exit 1")
        self.shim("update-desktop-database", "exit 0")
        shell_bin = Path(OPTIONS.shell).resolve().parent
        self.env = dict(os.environ)
        self.env.update(HOME=shell_path(self.home),
                        PATH=shell_path(self.shims) + ":" + shell_path(shell_bin) + ":/usr/bin:/bin",
                        TMPDIR=shell_path(self.root), TEMP=str(self.root), TMP=str(self.root),
                        FIXTURE_CALLS=shell_path(self.calls))
        if os.name == "nt":
            # Git Bash otherwise copies a symlink's referent on Windows. Request
            # MSYS-emulated links; this does not require or change OS privileges.
            self.env["MSYS"] = "winsymlinks:sys"
        for key in ("XDG_DATA_HOME", "XDG_CONFIG_HOME", "USAGEBAR_DIR", "USAGEBAR_CODEX_EXE"):
            self.env.pop(key, None)
        self.addCleanup(self.check_no_launch)

    def check_no_launch(self):
        self.assertFalse(self.calls.exists(), "installer invoked a forbidden desktop/security/account command")

    def shim(self, name, body):
        path = self.shims / name
        path.write_text("#!/bin/sh\n" + body + "\n", encoding="utf-8", newline="\n")
        path.chmod(0o755)

    def fixture(self, platform):
        for name in ("install", "uninstall"):
            shutil.copyfile(SCRIPTS / f"{name}-{platform}.sh", self.package / f"{name}.sh")
        payload = self.package / ("app" if platform == "linux" else "UsageBar.app/Contents/MacOS")
        payload.mkdir(parents=True)
        suffix = "so" if platform == "linux" else "dylib"
        for name in ("UsageBar", "UsageBar.dll", "UsageBar.deps.json", "UsageBar.runtimeconfig.json",
                     f"libhostfxr.{suffix}", f"libhostpolicy.{suffix}", f"libcoreclr.{suffix}"):
            (payload / name).write_text("synthetic fixture, never execute\n", encoding="utf-8")
        (payload / "UsageBar").chmod(0o755)
        if platform == "macos":
            (payload.parent / "Info.plist").write_text("synthetic bundle fixture\n", encoding="utf-8")
        else:
            (self.package / "usagebar.png").write_bytes(b"synthetic icon fixture")
        return payload

    def run_script(self, name, expected=0):
        command = [OPTIONS.shell, str(self.package / f"{name}.sh")]
        result = subprocess.run(command, cwd=self.root, env=self.env, capture_output=True,
                                text=True, timeout=20,
                                creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0)
        receipt = {"test": self.id(), "command": command, "returncode": result.returncode,
                   "stdout": result.stdout, "stderr": result.stderr}
        with (Path(OPTIONS.scratch) / "commands.jsonl").open("a", encoding="utf-8") as log:
            log.write(json.dumps(receipt) + "\n")
        if expected == 0:
            self.assertEqual(result.returncode, 0, receipt)
        else:
            self.assertNotEqual(result.returncode, 0, receipt)
        return result

    def test_linux_aliased_opt_receipt_matches_physical_autostart(self):
        self.fixture("linux")
        data = self.keep_user_data()
        physical = self.root / "physical opt"
        physical.mkdir()
        (self.home / ".local").mkdir()
        self.make_link(physical, self.home / ".local/opt")
        self.run_script("install")
        # Model Environment.ProcessPath on Linux (/proc/self/exe), not the
        # lexical HOME alias. Do not copy the receipt as the expected entry.
        exe = shell_path(physical) + "/usagebar/UsageBar"
        entry = ('[Desktop Entry]\nType=Application\nName=Usage Bar\n'
                 'Comment=Claude and Codex usage on the screen edge\n'
                 f'Exec="{exe}"\nIcon=usagebar\nTerminal=false\n'
                 'X-GNOME-Autostart-enabled=true\n')
        agent = self.home / ".config/autostart/usagebar.desktop"
        agent.parent.mkdir(parents=True, exist_ok=True)
        agent.write_text(entry, encoding="utf-8", newline="\n")
        receipt = physical / "usagebar/.usagebar-install/autostart.desktop"
        self.assertEqual(receipt.read_bytes(), agent.read_bytes())
        self.run_script("uninstall")
        self.assertFalse(agent.exists())
        self.assertFalse((physical / "usagebar").exists())
        self.assert_user_data(data)

    def test_linux_redundant_home_uses_physical_exec(self):
        self.fixture("linux")
        (self.home / "redundant").mkdir()
        self.env["HOME"] = shell_path(self.home) + "/redundant/../."
        self.run_script("install")
        opt = self.home / ".local/opt/usagebar"
        agent = self.home / ".config/autostart/usagebar.desktop"
        agent.parent.mkdir(parents=True)
        entry = (opt / ".usagebar-install/autostart.desktop").read_text(encoding="utf-8")
        exe = shell_path(self.home) + "/.local/opt/usagebar/UsageBar"
        self.assertIn(f'Exec="{exe}"\n', entry)
        agent.write_text(entry, encoding="utf-8", newline="\n")
        self.run_script("uninstall")
        self.assertFalse(agent.exists())
        self.assertFalse(opt.exists())
        self.assertFalse((self.home / ".local/bin/usagebar").exists())

    def test_documented_statusline_keeps_renderer_input_when_capture_exits(self):
        self.fixture("linux")
        bash = OPTIONS.bash or str(Path(OPTIONS.shell).with_name("bash.exe" if os.name == "nt" else "bash"))
        source = (SCRIPTS / "UNIX-SETUP.md").read_text(encoding="utf-8")
        wrapper = source.split("#!/bin/bash\n", 1)[1].split("\n```", 1)[0]
        helper = self.root / "capture-helper"
        renderer = self.home / ".claude/my-existing-line.sh"
        renderer.parent.mkdir(parents=True)
        renderer.write_text('#!/bin/sh\ncat\n', encoding="utf-8", newline="\n")
        renderer.chmod(0o755)
        script = self.root / "wrapper.sh"
        script.write_text(wrapper.replace("/path/to/UsageBar", shell_path(helper))
                          .replace("/path/to/data", shell_path(self.root / "data")) + "\n",
                          encoding="utf-8", newline="\n")
        # Larger than pipe buffers and the helper's 64 KiB input limit.
        payload = json.dumps({"synthetic": "x" * (1024 * 1024)}).encode()
        for behavior in (None, "exit 17", "dd bs=1024 count=1 >/dev/null 2>&1; exit 0"):
            with self.subTest(capture=behavior or "cannot launch"):
                if behavior is not None:
                    helper.write_text("#!/bin/sh\n" + behavior + "\n", encoding="utf-8", newline="\n")
                    helper.chmod(0o755)
                result = subprocess.run([bash, str(script)], input=payload, env=self.env, cwd=self.root,
                                        capture_output=True, timeout=20,
                                        creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0)
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertEqual(len(result.stdout), len(payload), "existing renderer input was truncated")
                self.assertEqual(result.stdout, payload)

    def test_linux_existing_target_refused(self):
        self.fixture("linux")
        target = self.home / ".local/opt/usagebar"
        target.mkdir(parents=True)
        (target / "unrelated.txt").write_text("must survive", encoding="utf-8")
        before = tree(self.home)
        self.run_script("install", expected=1)
        self.assertEqual(tree(self.home), before)

    def test_linux_uninstall_unowned_target_refused(self):
        self.fixture("linux")
        target = self.home / ".local/opt/usagebar"
        target.mkdir(parents=True)
        (target / "unrelated.txt").write_text("must survive", encoding="utf-8")
        config = self.home / ".config/autostart"
        config.mkdir(parents=True)
        (config / "usagebar.desktop").write_text("other app", encoding="utf-8")
        before = tree(self.home)
        self.run_script("uninstall", expected=1)
        self.assertEqual(tree(self.home), before)

    def test_macos_existing_target_refused(self):
        self.fixture("macos")
        target = self.home / "Applications/UsageBar.app"
        target.mkdir(parents=True)
        (target / "unrelated.txt").write_text("must survive", encoding="utf-8")
        before = tree(self.home)
        self.run_script("install", expected=1)
        self.assertEqual(tree(self.home), before)

    def test_macos_uninstall_unowned_target_refused(self):
        self.fixture("macos")
        target = self.home / "Applications/UsageBar.app"
        target.mkdir(parents=True)
        (target / "unrelated.txt").write_text("must survive", encoding="utf-8")
        agent = self.home / "Library/LaunchAgents/io.github.husseinshukri.usagebar.plist"
        agent.parent.mkdir(parents=True)
        agent.write_text("other program", encoding="utf-8")
        before = tree(self.home)
        self.run_script("uninstall", expected=1)
        self.assertEqual(tree(self.home), before)

    def keep_user_data(self):
        for name in (".config/UsageBar/settings.json", "Library/Application Support/UsageBar/settings.json",
                     ".claude/settings.json", ".codex/auth.json", "separate-data/claude-usage.json"):
            item = self.home / name
            item.parent.mkdir(parents=True, exist_ok=True)
            item.write_text("synthetic pre-existing data; must survive\n", encoding="utf-8")
        self.env["USAGEBAR_DIR"] = shell_path(self.home / "separate-data")
        return {name: (self.home / name).read_bytes() for name in (
            ".config/UsageBar/settings.json", "Library/Application Support/UsageBar/settings.json",
            ".claude/settings.json", ".codex/auth.json", "separate-data/claude-usage.json")}

    def assert_user_data(self, saved):
        for name, expected in saved.items():
            self.assertEqual((self.home / name).read_bytes(), expected, name)

    def test_linux_roundtrip_preserves_data(self):
        payload = self.fixture("linux")
        data = self.keep_user_data()
        self.run_script("install")
        opt = self.home / ".local/opt/usagebar"
        for source in payload.iterdir():
            self.assertEqual((opt / source.name).read_bytes(), source.read_bytes())
        self.assertEqual((opt / ".usagebar-install/owner").read_text().strip(), "usagebar-per-user-linux-v1")
        self.assertTrue((self.home / ".local/share/applications/usagebar-window.desktop").exists())
        self.assertFalse((self.home / ".config/autostart/usagebar.desktop").exists())
        agent = self.home / ".config/autostart/usagebar.desktop"
        agent.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(opt / ".usagebar-install/autostart.desktop", agent)
        self.run_script("uninstall")
        self.assertFalse(opt.exists())
        self.assertFalse((self.home / ".local/bin/usagebar").exists())
        self.assertFalse((self.home / ".local/share/applications/usagebar.desktop").exists())
        self.assertFalse((self.home / ".local/share/applications/usagebar-window.desktop").exists())
        self.assertFalse((self.home / ".local/share/icons/hicolor/256x256/apps/usagebar.png").exists())
        self.assertFalse(agent.exists())
        self.assert_user_data(data)
        before = tree(self.home)
        self.run_script("uninstall")
        self.assertEqual(tree(self.home), before)

    def test_macos_roundtrip_preserves_data(self):
        payload = self.fixture("macos")
        data = self.keep_user_data()
        self.run_script("install")
        app = self.home / "Applications/UsageBar.app"
        for source in payload.iterdir():
            self.assertEqual((app / "Contents/MacOS" / source.name).read_bytes(), source.read_bytes())
        self.assertEqual((app / ".usagebar-install/owner").read_text().strip(), "usagebar-per-user-macos-v1")
        agent = self.home / "Library/LaunchAgents/io.github.husseinshukri.usagebar.plist"
        self.assertFalse(agent.exists())
        agent.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(app / ".usagebar-install/autostart.plist", agent)
        self.run_script("uninstall")
        self.assertFalse(app.exists())
        self.assertFalse(agent.exists())
        self.assert_user_data(data)
        before = tree(self.home)
        self.run_script("uninstall")
        self.assertEqual(tree(self.home), before)

    def test_missing_bundled_runtime_refused_before_writes(self):
        for platform, suffix in (("linux", "so"), ("macos", "dylib")):
            if list(self.package.iterdir()):
                shutil.rmtree(self.package)
                self.package.mkdir()
            payload = self.fixture(platform)
            for name in ("UsageBar", "UsageBar.dll", "UsageBar.deps.json", "UsageBar.runtimeconfig.json",
                         f"libhostfxr.{suffix}", f"libhostpolicy.{suffix}", f"libcoreclr.{suffix}"):
                with self.subTest(platform=platform, missing=name):
                    item = payload / name
                    saved = item.read_bytes()
                    item.unlink()
                    before = tree(self.home)
                    self.run_script("install", expected=1)
                    self.assertEqual(tree(self.home), before)
                    item.write_bytes(saved)

    def test_linux_each_integration_collision_refused(self):
        self.fixture("linux")
        for name in (".local/bin/usagebar", ".local/share/applications/usagebar.desktop",
                     ".local/share/applications/usagebar-window.desktop",
                     ".local/share/icons/hicolor/256x256/apps/usagebar.png"):
            with self.subTest(target=name):
                target = self.home / name
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_text("unrelated existing target\n", encoding="utf-8")
                before = tree(self.home)
                self.run_script("install", expected=1)
                self.assertEqual(tree(self.home), before)
                target.unlink()

    def test_linux_uninstall_keeps_changed_integrations(self):
        self.fixture("linux")
        self.run_script("install")
        changed = []
        for name in (".local/share/applications/usagebar.desktop", ".local/share/applications/usagebar-window.desktop",
                     ".local/share/icons/hicolor/256x256/apps/usagebar.png", ".config/autostart/usagebar.desktop"):
            target = self.home / name
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text("changed or unrelated integration\n", encoding="utf-8")
            changed.append(target)
        command = self.home / ".local/bin/usagebar"
        command.unlink()
        command.write_text("other program\n", encoding="utf-8")
        changed.append(command)
        before = {str(item): item.read_bytes() for item in changed}
        self.run_script("uninstall")
        self.assertEqual({str(item): item.read_bytes() for item in changed}, before)

    def test_macos_uninstall_keeps_changed_login_entry(self):
        self.fixture("macos")
        self.run_script("install")
        agent = self.home / "Library/LaunchAgents/io.github.husseinshukri.usagebar.plist"
        agent.parent.mkdir(parents=True, exist_ok=True)
        agent.write_text("other program\n", encoding="utf-8")
        before = agent.read_bytes()
        self.run_script("uninstall")
        self.assertEqual(agent.read_bytes(), before)

    def test_running_user_process_refuses_install_and_uninstall(self):
        self.fixture("linux")
        self.shim("pgrep", "exit 0")
        before = tree(self.home)
        self.run_script("install", expected=1)
        self.assertEqual(tree(self.home), before)
        self.shim("pgrep", "exit 1")
        self.run_script("install")
        before = tree(self.home)
        self.shim("pgrep", "exit 0")
        self.run_script("uninstall", expected=1)
        self.assertEqual(tree(self.home), before)

    def test_linux_absolute_xdg_roundtrip(self):
        self.fixture("linux")
        data = self.root / "xdg data"
        config = self.root / "xdg config"
        self.env.update(XDG_DATA_HOME=shell_path(data), XDG_CONFIG_HOME=shell_path(config))
        self.run_script("install")
        self.assertTrue((data / "applications/usagebar.desktop").exists())
        self.assertFalse((self.home / ".local/share/applications/usagebar.desktop").exists())
        agent = config / "autostart/usagebar.desktop"
        agent.parent.mkdir(parents=True)
        shutil.copyfile(self.home / ".local/opt/usagebar/.usagebar-install/autostart.desktop", agent)
        self.run_script("uninstall")
        self.assertFalse((data / "applications/usagebar.desktop").exists())
        self.assertFalse(agent.exists())

    def test_linux_relative_xdg_values_ignored(self):
        self.fixture("linux")
        self.env.update(XDG_DATA_HOME="relative-data", XDG_CONFIG_HOME="relative-config")
        self.run_script("install")
        self.assertTrue((self.home / ".local/share/applications/usagebar.desktop").exists())
        self.assertFalse((self.root / "relative-data").exists())
        self.run_script("uninstall")
        self.assertFalse((self.root / "relative-config").exists())

    def test_repeated_install_refuses_even_owned_target(self):
        for platform in ("linux", "macos"):
            with self.subTest(platform=platform):
                if list(self.package.iterdir()):
                    shutil.rmtree(self.package)
                    self.package.mkdir()
                self.fixture(platform)
                self.run_script("install")
                before = tree(self.home)
                self.run_script("install", expected=1)
                self.assertEqual(tree(self.home), before)
                self.run_script("uninstall")

    def make_link(self, target, link):
        command = [OPTIONS.shell, "-c", 'ln -s "$1" "$2" && test -L "$2"', "fixture",
                   shell_path(target), shell_path(link)]
        result = subprocess.run(command, env=self.env, cwd=self.root, capture_output=True, text=True,
                                timeout=10, creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0)
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_dangling_install_target_links_refused(self):
        for platform, name in (("linux", ".local/opt/usagebar"), ("macos", "Applications/UsageBar.app")):
            with self.subTest(platform=platform):
                if list(self.package.iterdir()):
                    shutil.rmtree(self.package)
                    self.package.mkdir()
                self.fixture(platform)
                target = self.home / name
                target.parent.mkdir(parents=True, exist_ok=True)
                self.make_link(self.root / "absent-referent", target)
                before = tree(self.home)
                self.run_script("install", expected=1)
                self.assertEqual(tree(self.home), before)
                target.unlink()

    def test_uninstall_refuses_target_directory_symlink(self):
        for platform, name in (("linux", ".local/opt/usagebar"), ("macos", "Applications/UsageBar.app")):
            with self.subTest(platform=platform):
                if list(self.package.iterdir()):
                    shutil.rmtree(self.package)
                    self.package.mkdir()
                self.fixture(platform)
                other = self.root / (platform + "-unrelated")
                other.mkdir()
                marker = other / ".usagebar-install/owner"
                marker.parent.mkdir()
                marker.write_text(f"usagebar-per-user-{platform}-v1\n", encoding="utf-8")
                (other / "unrelated.txt").write_text("keep me", encoding="utf-8")
                target = self.home / name
                target.parent.mkdir(parents=True, exist_ok=True)
                self.make_link(other, target)
                before, outside = tree(self.home), tree(other)
                self.run_script("uninstall", expected=1)
                self.assertEqual(tree(self.home), before)
                self.assertEqual(tree(other), outside)
                target.unlink()

    def test_linux_launcher_escaping(self):
        self.fixture("linux")
        if os.name == "nt":
            # Windows filenames cannot contain a quote/backslash. Exercise %/$/` here;
            # the same test additionally covers those characters on a Unix host.
            special = 'home %f $HOME `literal` &'
        else:
            special = 'home %f $HOME `literal` & "quote" \\slash'
        self.home = self.root / special
        self.home.mkdir()
        self.env["HOME"] = shell_path(self.home)
        self.run_script("install")
        exe = shell_path(self.home) + "/.local/opt/usagebar/UsageBar"
        escaped = ""
        for char in exe:
            escaped += "%%" if char == "%" else "\\\\\\\\" if char == "\\" else "\\\\" + char if char in '\"`$' else char
        entry = (self.home / ".local/share/applications/usagebar.desktop").read_text(encoding="utf-8")
        self.assertIn(f'Exec="{escaped}"\n', entry)
        self.run_script("uninstall")

    def test_macos_launchagent_xml_escaping(self):
        import plistlib
        self.fixture("macos")
        self.home = self.root / "home & apostrophe's"
        self.home.mkdir()
        self.env["HOME"] = shell_path(self.home)
        self.run_script("install")
        receipt = self.home / "Applications/UsageBar.app/.usagebar-install/autostart.plist"
        parsed = plistlib.loads(receipt.read_bytes())
        self.assertEqual(parsed["ProgramArguments"], [shell_path(self.home) + "/Applications/UsageBar.app/Contents/MacOS/UsageBar"])
        self.run_script("uninstall")

    def test_failed_final_copy_rolls_back_only_new_targets(self):
        for platform, target_name in (("linux", ".local/opt/usagebar"), ("macos", "Applications/UsageBar.app")):
            with self.subTest(platform=platform):
                if list(self.package.iterdir()):
                    shutil.rmtree(self.package)
                    self.package.mkdir()
                self.fixture(platform)
                data = self.keep_user_data()
                target = self.home / target_name
                self.env["FIXTURE_FINAL"] = shell_path(target) + "/"
                self.shim("cp", 'last=""; for arg do last=$arg; done\n'
                          'if [ "$last" = "$FIXTURE_FINAL" ]; then exit 12; fi\nexec /usr/bin/cp "$@"')
                self.run_script("install", expected=1)
                self.assertFalse(target.exists())
                self.assert_user_data(data)
                self.assertFalse(list(target.parent.glob(".usagebar-install.*")))
                self.assertFalse((self.home / ".local/bin/usagebar").exists())

    def test_late_command_directory_collision_is_preserved_and_rolled_back(self):
        self.fixture("linux")
        data = self.keep_user_data()
        command = self.home / ".local/bin/usagebar"
        self.env["FIXTURE_COLLISION"] = shell_path(command)
        # Arrive after preflight, exactly when the real link operation runs.
        self.shim("ln", 'mkdir "$FIXTURE_COLLISION" || exit $?\nexec /usr/bin/ln "$@"')
        self.run_script("install", expected=1)
        self.assertTrue(command.is_dir())
        self.assertEqual(list(command.iterdir()), [], "must not create a link inside the late directory")
        self.assertFalse((self.home / ".local/opt/usagebar").exists())
        self.assertFalse(list((self.home / ".local/opt").glob(".usagebar-install.*")))
        self.assertFalse((self.home / ".local/share/applications/usagebar.desktop").exists())
        self.assert_user_data(data)

    def test_late_menu_collision_is_not_overwritten_or_rolled_back(self):
        self.fixture("linux")
        data = self.keep_user_data()
        menu = self.home / ".local/share/applications/usagebar.desktop"
        self.env["FIXTURE_COLLISION"] = shell_path(menu)
        self.shim("ln", '/usr/bin/ln "$@" || exit $?\nprintf "unrelated late arrival\\n" > "$FIXTURE_COLLISION"')
        self.run_script("install", expected=1)
        self.assertEqual(menu.read_text(encoding="utf-8"), "unrelated late arrival\n")
        self.assertFalse((self.home / ".local/opt/usagebar").exists())
        self.assertFalse((self.home / ".local/bin/usagebar").exists())
        self.assert_user_data(data)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--scratch", required=True)
    parser.add_argument("--shell", required=True)
    parser.add_argument("--bash", help="Bash for the documented status-line wrapper (default: beside --shell)")
    OPTIONS, rest = parser.parse_known_args()
    scratch = Path(OPTIONS.scratch).resolve()
    scratch.mkdir(parents=True, exist_ok=True)
    OPTIONS.scratch = str(scratch)
    names = ["install-linux.sh", "uninstall-linux.sh", "install-macos.sh", "uninstall-macos.sh", "UNIX-SETUP.md", "test_installers.py"]
    hashes = {name: hashlib.sha256((SCRIPTS / name).read_bytes()).hexdigest() for name in names}
    program = unittest.main(argv=[sys.argv[0], *rest], exit=False)
    result = program.result
    summary = {"tests_run": result.testsRun, "success": result.wasSuccessful(),
               "failures": [(str(test), error) for test, error in result.failures],
               "errors": [(str(test), error) for test, error in result.errors],
               "skipped": [(str(test), reason) for test, reason in result.skipped],
               "shell": OPTIONS.shell, "host": sys.platform, "python": sys.version,
               "scope": "Synthetic scratch HOME, no GUI/native-runtime execution; pgrep and desktop database are fixtures",
               "symlinks": "MSYS emulation (not Windows native links)" if os.name == "nt" else "native host links",
               "source_sha256": hashes,
               "sources_unchanged_during_run": hashes == {name: hashlib.sha256((SCRIPTS / name).read_bytes()).hexdigest() for name in names}}
    (scratch / "summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    sys.exit(0 if result.wasSuccessful() and summary["sources_unchanged_during_run"] else 1)
