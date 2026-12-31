"""Create the Windows runtime archive after build.ps1."""
from hashlib import sha256
import json
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED

root = Path(__file__).resolve().parent
meta = json.loads((root / "package.json").read_text(encoding="utf-8-sig"))
name, version = meta["displayName"], meta["version"]
output = root / "dist"
output.mkdir(exist_ok=True)
archive = output / f"deepseek-harness-KeAideNi-{version}-Windows-x64.zip"
files = [
    "README.md", "package.json", "index.js", "icon.svg", "cordis.patch.yml",
    "locale/zh.json", "locale/en.json", "安装到DeepSeek.cmd", "运行自检.cmd", "修复子桌面显示.cmd",
    "EdgeShortcut.ps1", "设置桌面Edge.cmd",
    "Install.ps1", "Check.ps1", "Installation.ps1", "app/AxMSTSCLib.dll", "app/MSTSCLib.dll",
    *(f"app/{name}.{suffix}" for suffix in ("exe", "dll", "deps.json", "runtimeconfig.json")),
]
for locale in ("zh", "en"):
    info = json.loads((root / f"locale/{locale}.json").read_text(encoding="utf-8-sig"))
    if info["meta"]["title"] != name:
        raise ValueError("Plugin title mismatch")
apps = json.loads((root / f"app/{name}.deps.json").read_text(encoding="utf-8-sig"))
if f"{name}/{version}" not in apps["libraries"]:
    raise ValueError("Rebuild before packaging this version")
content = {key: (root / key).read_bytes() for key in files}
content["SHA256SUMS.txt"] = "".join(
    f"{sha256(data).hexdigest()}  {key}\n" for key, data in content.items()
).encode()
with ZipFile(archive, "w", ZIP_DEFLATED, compresslevel=9) as z:
    for key, data in content.items():
        z.writestr(f"{name}/{key}", data)
with ZipFile(archive) as z:
    for key, data in content.items():
        if z.read(f"{name}/{key}") != data:
            raise ValueError(key)
digest = sha256(archive.read_bytes()).hexdigest()
output.joinpath("SHA256SUMS.txt").write_text(f"{digest}  {archive.name}\n", encoding="utf8")
print(archive.name, archive.stat().st_size, digest)
