"""Bump Luminous version across VERSION, README, macOS Info.plist, and Windows manifest/AssemblyInfo.

Usage:
    python3 tools/bump_version.py          # auto-increment minor version (e.g. 2.3 -> 2.4)
    python3 tools/bump_version.py 2.5      # set explicit version
"""
import re
import sys
from pathlib import Path

root = Path(__file__).resolve().parent.parent
version_file = root / "VERSION"
current = version_file.read_text(encoding="utf-8").strip()

if len(sys.argv) > 1:
    next_ver = sys.argv[1].strip()
else:
    parts = [int(x) for x in current.split(".")]
    parts[-1] += 1
    next_ver = ".".join(str(x) for x in parts)

parts4 = (next_ver.split(".") + ["0", "0", "0", "0"])[:4]
ver4 = ".".join(parts4)

version_file.write_text(next_ver + "\n", encoding="utf-8")

readme = root / "README.md"
readme.write_text(
    re.sub(r"^(# Luminous 流光壁纸 )[\d.]+", rf"\g<1>{next_ver}", readme.read_text(encoding="utf-8"), count=1, flags=re.M),
    encoding="utf-8",
)

plist = root / "Mac" / "Info.plist"
plist_text = plist.read_text(encoding="utf-8")
plist_text = re.sub(
    r"(<key>CFBundleShortVersionString</key><string>)[^<]+(</string>)",
    rf"\g<1>{next_ver}\g<2>",
    plist_text,
)
plist_text = re.sub(
    r"(<key>CFBundleVersion</key><string>)(\d+)(</string>)",
    lambda m: f"{m.group(1)}{int(m.group(2)) + 1}{m.group(3)}",
    plist_text,
)
plist.write_text(plist_text, encoding="utf-8")

manifest = root / "Windows" / "Luminous.manifest"
manifest.write_text(
    re.sub(r'(<assemblyIdentity version=")[^"]+(")', rf"\g<1>{ver4}\g<2>", manifest.read_text(encoding="utf-8")),
    encoding="utf-8",
)

asm = root / "Windows" / "AssemblyInfo.cs"
asm_text = asm.read_text(encoding="utf-8")
asm_text = re.sub(r'(AssemblyVersion\(")[^"]+("\))', rf"\g<1>{ver4}\g<2>", asm_text)
asm_text = re.sub(r'(AssemblyFileVersion\(")[^"]+("\))', rf"\g<1>{ver4}\g<2>", asm_text)
asm.write_text(asm_text, encoding="utf-8")

print(f"Updated version: {current} -> {next_ver} ({ver4})")
