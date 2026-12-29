#!/usr/bin/env python3
"""Zip the built plugin and list it in manifest.json, the file Jellyfin's plugin catalog reads.

Usage: package.py VERSION DOWNLOAD_BASE_URL [CHANGELOG]
"""
import datetime, hashlib, json, pathlib, re, sys, zipfile

version, base = sys.argv[1], sys.argv[2].rstrip("/")
notes = sys.argv[3] if len(sys.argv) > 3 else ""
if not re.fullmatch(r"\d+\.\d+\.\d+", version):
    sys.exit("The version must look like 1.2.3")
root = pathlib.Path(__file__).resolve().parent
name = f"discover_{version}.zip"
target = root / "dist" / name
# The plugin plus the torrent engine it ships with. Jellyfin itself provides everything else in dist/.
SHIPPED = re.compile(r"(Jellyfin\.Plugin\.Discover|MonoTorrent(\.\w+)?|ReusableTasks|Mono\.Nat)\.dll")
dlls = sorted(p for p in (root / "dist").glob("*.dll") if SHIPPED.fullmatch(p.name))
if not any(p.name == "MonoTorrent.Client.dll" for p in dlls):
    sys.exit("MonoTorrent is missing from dist/; the built-in streaming engine would not load.")
with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as z:
    for p in dlls:
        z.write(p, p.name)

abi = re.search(r'Jellyfin\.Controller" Version="([\d.]+)"', (root / "Jellyfin.Plugin.Discover.csproj").read_text())[1]
path = root / "manifest.json"
manifest = json.loads(path.read_text())
versions = [v for v in manifest[0]["versions"] if v["version"] != version + ".0"]
versions.insert(0, {
    "version": version + ".0",
    "changelog": notes,
    "targetAbi": abi + ".0",
    "sourceUrl": f"{base}/{name}",
    "checksum": hashlib.md5(target.read_bytes()).hexdigest(),  # Jellyfin expects MD5 here
    "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
})
manifest[0]["versions"] = versions
path.write_text(json.dumps(manifest, indent=2) + "\n")
print(target)
