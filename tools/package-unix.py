"""Build the macOS and Linux packages of Usage Bar (src/UsageBar.Desktop) from any host with the .NET 10 SDK.

    python tools/package-unix.py [--rid osx-arm64 --rid linux-x64 ...] [--out dist/unix]

Each package is self-contained (no .NET needed on the target) and untrimmed:
  UsageBar-<version>-osx-<arch>.zip      UsageBar.app + install.sh + UNIX-SETUP.md + LICENSE.txt
  usagebar-<version>-linux-<arch>.tar.gz app/ + install.sh + uninstall.sh + usagebar.png + UNIX-SETUP.md + LICENSE.txt
File modes are written into the archives (executables 0755), so nothing needs chmod after unpacking. A .sha256 file is written
next to each package. The icons are the PNG frames of Icon/AppIcon.ico. Standard library only.
"""
from __future__ import annotations

import argparse
import hashlib
import io
import os
import re
import shutil
import stat
import subprocess
import sys
import tarfile
import tempfile
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PROJECT = ROOT / "src" / "UsageBar.Desktop" / "UsageBar.Desktop.csproj"
RIDS = ["osx-arm64", "osx-x64", "linux-x64", "linux-arm64"]
RUNTIME = "10.0.15"
BUNDLE_ID = "io.github.husseinshukri.usagebar"


def version() -> str:
    text = (ROOT / "Directory.Build.props").read_text(encoding="utf-8")
    return re.search(r"<Version>([^<]+)</Version>", text).group(1)


def publish(rid: str, out: Path) -> Path:
    target = out / "publish" / rid
    shutil.rmtree(target, ignore_errors=True)
    env = dict(os.environ, AVALONIA_TELEMETRY_OPTOUT="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")
    command = ["dotnet", "publish", str(PROJECT), "-c", "Release", "-r", rid, "--self-contained", "true",
               f"-p:RuntimeFrameworkVersion={RUNTIME}", "-p:PublishTrimmed=false", "-p:PublishSingleFile=false",
               "-p:PublishAot=false", "-p:UseAppHost=true", "-p:DebugType=none", "-p:UseSharedCompilation=false",
               "-m:1", "--disable-build-servers", "-o", str(target)]
    flags = subprocess.CREATE_NO_WINDOW if sys.platform == "win32" else 0
    # Pass a global property: Directory.Build.props overrides an environment-only ArtifactsPath.
    with tempfile.TemporaryDirectory(prefix=".usagebar-build-", dir=out) as artifacts:
        result = subprocess.run([*command, f"-p:ArtifactsPath={Path(artifacts).resolve()}"], env=env,
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
                                encoding="utf-8", errors="replace", creationflags=flags, timeout=900)
    (out / f"publish-{rid}.log").write_text(result.stdout, encoding="utf-8")
    if result.returncode != 0:
        raise SystemExit(f"publish {rid} failed, see {out / f'publish-{rid}.log'}")
    for pdb in target.glob("*.pdb"):
        pdb.unlink()
    return target


def is_executable(path: Path) -> bool:
    """Mach-O and ELF files, plus the scripts, get 0755; everything else 0644."""
    if path.suffix == ".sh":
        return True
    with path.open("rb") as f:
        head = f.read(4)
    return head in (b"\x7fELF", b"\xcf\xfa\xed\xfe", b"\xca\xfe\xba\xbe", b"\xbe\xba\xfe\xca")


def icon_frames() -> dict[int, bytes]:
    """The PNG frames inside Icon/AppIcon.ico, by pixel size (every frame of that icon is PNG-compressed)."""
    data = (ROOT / "Icon" / "AppIcon.ico").read_bytes()
    frames = {}
    for i in range(int.from_bytes(data[4:6], "little")):
        entry = data[6 + 16 * i: 22 + 16 * i]
        size, offset = int.from_bytes(entry[8:12], "little"), int.from_bytes(entry[12:16], "little")
        png = data[offset: offset + size]
        if png.startswith(b"\x89PNG"):
            frames[entry[0] or 256] = png
    return frames


def icns() -> bytes | None:
    """An .icns of the icon's PNG frames (16 to 256 px; the source icon has no larger frame)."""
    frames = icon_frames()
    parts = [kind + (len(frames[size]) + 8).to_bytes(4, "big") + frames[size]
             for kind, size in ((b"icp4", 16), (b"icp5", 32), (b"icp6", 64), (b"ic08", 256)) if size in frames]
    if not parts:
        return None
    body = b"".join(parts)
    return b"icns" + (len(body) + 8).to_bytes(4, "big") + body


def info_plist(ver: str) -> str:
    entries = {
        "CFBundleName": "Usage Bar", "CFBundleDisplayName": "Usage Bar", "CFBundleIdentifier": BUNDLE_ID,
        "CFBundleExecutable": "UsageBar", "CFBundlePackageType": "APPL", "CFBundleIconFile": "AppIcon",
        "CFBundleVersion": ver, "CFBundleShortVersionString": ver, "LSMinimumSystemVersion": "12.0",
        "LSApplicationCategoryType": "public.app-category.utilities",
        "NSHumanReadableCopyright": "MIT licence. Independent of Anthropic and OpenAI.",
    }
    lines = ['<?xml version="1.0" encoding="UTF-8"?>',
             '<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">',
             '<plist version="1.0">', "<dict>"]
    for key, value in entries.items():
        lines += [f"  <key>{key}</key>", f"  <string>{value}</string>"]
    lines += ["  <key>LSUIElement</key>", "  <true/>", "  <key>NSHighResolutionCapable</key>", "  <true/>", "</dict>", "</plist>", ""]
    return "\n".join(lines)


def text_file(name: str) -> bytes:
    return (ROOT / "packaging" / "unix" / name).read_bytes().replace(b"\r\n", b"\n")


def package_mac(rid: str, files: Path, out: Path, ver: str) -> Path:
    top = f"UsageBar-{ver}-{rid}"
    target = out / f"{top}.zip"
    entries: list[tuple[str, bytes, int]] = []
    for path in sorted(files.rglob("*")):
        if path.is_file():
            entries.append((f"{top}/UsageBar.app/Contents/MacOS/{path.relative_to(files).as_posix()}", path.read_bytes(),
                            0o755 if is_executable(path) else 0o644))
    entries.append((f"{top}/UsageBar.app/Contents/Info.plist", info_plist(ver).encode(), 0o644))
    if (icon := icns()) is not None:
        entries.append((f"{top}/UsageBar.app/Contents/Resources/AppIcon.icns", icon, 0o644))
    entries.append((f"{top}/install.sh", text_file("install-macos.sh"), 0o755))
    entries.append((f"{top}/uninstall.sh", text_file("uninstall-macos.sh"), 0o755))
    entries.append((f"{top}/UNIX-SETUP.md", text_file("UNIX-SETUP.md"), 0o644))
    entries.append((f"{top}/LICENSE.txt", (ROOT / "LICENSE").read_bytes(), 0o644))
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        dirs = sorted({name.rsplit("/", i)[0] + "/" for name, _, _ in entries for i in range(1, name.count("/") + 1)})
        for d in dirs:
            info = zipfile.ZipInfo(d, date_time=(2026, 1, 1, 0, 0, 0))
            info.create_system = 3
            info.external_attr = (stat.S_IFDIR | 0o755) << 16 | 0x10
            z.writestr(info, b"")
        for name, data, mode in entries:
            info = zipfile.ZipInfo(name, date_time=(2026, 1, 1, 0, 0, 0))
            info.create_system = 3                      # Unix, so the modes below are honoured when unpacking
            info.external_attr = (stat.S_IFREG | mode) << 16
            info.compress_type = zipfile.ZIP_DEFLATED
            z.writestr(info, data)
    return target


def package_linux(rid: str, files: Path, out: Path, ver: str) -> Path:
    top = f"usagebar-{ver}-{rid}"
    target = out / f"{top}.tar.gz"

    def add(tar: tarfile.TarFile, name: str, data: bytes, mode: int) -> None:
        info = tarfile.TarInfo(f"{top}/{name}")
        info.size, info.mode, info.mtime, info.uname, info.gname = len(data), mode, 1767225600, "root", "root"
        tar.addfile(info, io.BytesIO(data))

    with tarfile.open(target, "w:gz", compresslevel=9, format=tarfile.PAX_FORMAT) as tar:
        for path in sorted(files.rglob("*")):
            if path.is_file():
                add(tar, "app/" + path.relative_to(files).as_posix(), path.read_bytes(), 0o755 if is_executable(path) else 0o644)
        add(tar, "install.sh", text_file("install-linux.sh"), 0o755)
        add(tar, "uninstall.sh", text_file("uninstall-linux.sh"), 0o755)
        add(tar, "UNIX-SETUP.md", text_file("UNIX-SETUP.md"), 0o644)
        add(tar, "LICENSE.txt", (ROOT / "LICENSE").read_bytes(), 0o644)
        if (png := icon_frames().get(256)) is not None:
            add(tar, "usagebar.png", png, 0o644)
    return target


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--rid", action="append", choices=RIDS)
    parser.add_argument("--out", default=str(ROOT / "dist" / "unix"))
    args = parser.parse_args()
    out = Path(args.out)
    out.mkdir(parents=True, exist_ok=True)
    ver = version()
    for rid in args.rid or RIDS:
        files = publish(rid, out)
        target = package_mac(rid, files, out, ver) if rid.startswith("osx") else package_linux(rid, files, out, ver)
        digest = hashlib.sha256(target.read_bytes()).hexdigest()
        Path(str(target) + ".sha256").write_text(f"{digest}  {target.name}\n", encoding="utf-8", newline="\n")
        print(f"{target.name}  {target.stat().st_size} bytes  sha256 {digest}")
        # The unpacked build and its log are work files: only the packages stay. A failed publish keeps its log (SystemExit above).
        shutil.rmtree(files, ignore_errors=True)
        (out / f"publish-{rid}.log").unlink(missing_ok=True)
    try:
        (out / "publish").rmdir()
    except OSError:
        pass
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
