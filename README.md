# Discover for Jellyfin

Search for a movie or show inside Jellyfin, see its artwork, details and cast, pick a release found by Jackett,
and send it to qBittorrent. Finished downloads are linked into the Movies or Shows library under a name that
Jellyfin identifies exactly, e.g. `Coco (2017) [tmdbid-354912]`, so artwork and metadata come out right.

- Built for Jellyfin 12.4 (.NET 10). Administrators only.
- Build: `./build.sh` (uses Docker). Result: `dist/Jellyfin.Plugin.Discover.dll`.
- Install: put the DLL in `<jellyfin data>/plugins/Discover_1.0.0.0/` and restart Jellyfin.
- Set up: Dashboard > Discover > gear icon. Needs the Jackett API key and the qBittorrent sign-in, stored as plain text.
- Linking needs downloads and libraries on the same drive. Nothing is copied, moved or deleted.
- Left in Downloads and marked for attention: packs with several films, and episodes whose numbers can't be read.
