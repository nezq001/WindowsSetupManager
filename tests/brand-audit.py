"""Check the public product page and list compatibility references in CI."""
import re
import subprocess
from pathlib import Path
from urllib.parse import unquote

files = set(subprocess.check_output(["git","ls-files","-z"]).decode().split("\0"))
for name in ("README.md", "README.en.md"):
    page = Path(name).read_text(encoding="utf-8")
    for link in re.findall(r'(?:\]\(|(?:src|href)=")([^")\s]+)', page):
        if link.startswith(("https://", "#")):
            continue
        target = unquote(link.split("#")[0])
        if target not in files or not Path(target).is_file():
            raise ValueError(f"{name}: broken link {target}")
        if target.endswith(".png") and not Path(target).read_bytes().startswith(b"\x89PNG\r\n\x1a\n"):
            raise ValueError(f"Invalid image: {target}")
    print(f"{name} relative links verified")
for path in sorted(files):
    if not path or not Path(path).is_file():
        continue
    if path.lower().endswith((".pfx", ".p12", ".key", ".exe", ".log", ".tmp", ".dll")):
        raise ValueError(f"Unexpected tracked artifact {path}")
    raw = Path(path).read_bytes()
    if b"\x00" in raw:
        continue
    data = raw.decode("utf-8-sig")
    if re.search("winquora", data, re.I):
        print("Historical or compatibility reference:", path)
        if path.startswith(("ui/", "broker/", "updater/", "core/")):
            raise ValueError(f"Unexpected old name in {path}")
