#!/usr/bin/env python3
"""Zip a built plugin and list it in manifest.json, the file Jellyfin's plugin catalog reads.

Usage: package.py VERSION DOWNLOAD_BASE_URL [CHANGELOG] [discover|foryou|captions|books]
"""
import datetime, hashlib, json, pathlib, re, sys, zipfile

version, base = sys.argv[1], sys.argv[2].rstrip("/")
notes = sys.argv[3] if len(sys.argv) > 3 else ""
if not re.fullmatch(r"\d+\.\d+\.\d+", version):
    sys.exit("The version must look like 1.2.3")
root = pathlib.Path(__file__).resolve().parent
plugin = sys.argv[4] if len(sys.argv) > 4 else "discover"
# Each plugin's folder, project name and ID. The catalog text is only needed the first time one is listed.
PLUGINS = {
    "discover": (".", "Discover", "5b0c7d0e-7a43-4f0c-9a52-3f6f0d1c8e27", {}),
    "foryou": ("ForYou", "ForYou", "8f2f6a0e-3d5b-4c53-9a43-6e1f0b7c2d94", {
        "name": "For You",
        "description": "Recommendations on Jellyfin's home page, based on what you watch, like and own. Pick one and get it with the Discover plugin, without leaving the page.",
        "overview": "Recommendations on the home page",
        "category": "General",
    }),
    "captions": ("Captions", "Captions", "c1a7e5d2-4b86-4f39-8e0d-5a9b3c72f614", {
        "name": "Captions",
        "description": "Finds captions for movies and shows on the internet, from the title's page or while watching. No account needed.",
        "overview": "Captions for movies and shows",
        "category": "Subtitles",
    }),
    "books": ("Books", "Books", "e4d2b7c9-51a8-4f06-9c3e-2b7a6d80f315", {
        "name": "Books",
        "description": "A better reader for EPUB books, comics and PDFs, with bookmarks, highlights and search. Adds shelves and recommendations to the Books page, which can be downloaded with the Discover plugin.",
        "overview": "A better book reader, and book recommendations",
        "category": "Books",
    }),
}
if plugin not in PLUGINS:
    sys.exit("The plugin must be one of: " + ", ".join(PLUGINS))
folder, short, guid, listing = PLUGINS[plugin]
home = root / folder
project = home / f"Jellyfin.Plugin.{short}.csproj"
name = f"{plugin}_{version}.zip"
target = home / "dist" / name
# The plugin plus the torrent engine it ships with. Jellyfin itself provides everything else in dist/.
SHIPPED = re.compile(r"(Jellyfin\.Plugin\.Discover|MonoTorrent(\.\w+)?|ReusableTasks|Mono\.Nat)\.dll" if plugin == "discover" else rf"Jellyfin\.Plugin\.{short}\.dll")
dlls = sorted(p for p in (home / "dist").glob("*.dll") if SHIPPED.fullmatch(p.name))
if not dlls:
    sys.exit("Build the plugin first.")
if plugin == "discover" and not any(p.name == "MonoTorrent.Client.dll" for p in dlls):
    sys.exit("MonoTorrent is missing from dist/; the built-in streaming engine would not load.")
with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as z:
    for p in dlls:
        z.write(p, p.name)

abi = re.search(r'Jellyfin\.Controller" Version="([\d.]+)"', project.read_text())[1]
path = root / "manifest.json"
manifest = json.loads(path.read_text())
entry = next((e for e in manifest if e["guid"] == guid), None)
if entry is None:
    entry = {"guid": guid, "owner": manifest[0]["owner"], **listing, "versions": []}
    manifest.append(entry)
versions = [v for v in entry["versions"] if v["version"] != version + ".0"]
versions.insert(0, {
    "version": version + ".0",
    "changelog": notes,
    "targetAbi": abi + ".0",
    "sourceUrl": f"{base}/{name}",
    "checksum": hashlib.md5(target.read_bytes()).hexdigest(),  # Jellyfin expects MD5 here
    "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
})
entry["versions"] = versions
path.write_text(json.dumps(manifest, indent=2) + "\n")
print(target)
