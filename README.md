# Discover for Jellyfin

Search for a movie or show inside Jellyfin, see its artwork, details and cast, pick a release found by Jackett,
and either **stream it straight away** or just download it with qBittorrent. Finished downloads are linked into your Movies or Shows folder under a name that
Jellyfin identifies exactly, e.g. `Coco (2017) [tmdbid-354912]`, so artwork and metadata come out right.

You need Jellyfin 12.4, [Jackett](https://github.com/Jackett/Jackett) and qBittorrent. Only Jellyfin administrators can use Discover.

## Install

1. In Jellyfin, open **Dashboard > Plugins**, go to the plugin repositories and add this address:

   ```
   https://raw.githubusercontent.com/Tanish0907/jellyfin-plugin-discover/main/manifest.json
   ```
2. Find **Discover** in the plugin catalog and click **Install**.
3. Restart Jellyfin.

New versions then show up in Jellyfin like any other plugin update.

**By hand instead:** download the zip from [Releases](https://github.com/Tanish0907/jellyfin-plugin-discover/releases),
unpack it into `<jellyfin data>/plugins/Discover/` and restart Jellyfin.

## Set up

Open **Dashboard > Discover** and click the gear icon.

| Setting | What to enter |
| --- | --- |
| Jackett address and API key | The key is at the top right of Jackett's page |
| qBittorrent address and sign-in | Your Web UI username and password |
| Folders | Where downloads, movies and shows are, as Jellyfin sees them |

Click **Save and test**. Each line should get a green tick.

The default addresses, `http://jackett:9117` and `http://qbittorrent:8080`, work when all three run in the same
Docker network. The API key and password are stored as plain text in the plugin's settings file.

## Streaming

Click **Stream** on a release, or **Watch** on something that is already downloading. qBittorrent fetches the video in
order, and it opens in Jellyfin's normal player once the start has arrived. The download carries on in the background
and is added to your library when it finishes.

- **Speed:** the download has to be at least as fast as the video plays. Discover tells you when it isn't.
- **Jumping ahead:** you can, but the player waits until the download reaches that point.
- **Season packs:** pick an episode first. It is downloaded before the others, which follow once it is complete.
  Changing episode half-way works, but loads less smoothly.
- **Subtitles:** text subtitles inside the video are only available after the download finishes.
- **Server load:** the server always repackages the stream, and converts it if your device can't play the format.
- **Other apps:** running streams also show up for administrators as a channel called "Discover streams".

Some private trackers don't allow downloading in order, so check their rules first.

## Good to know

- Linking needs downloads and libraries on the same drive. Files are not copied, moved or deleted.
- Packs with several films, and episodes whose numbers can't be read, stay in Downloads and are marked for attention.

## Build and release

- `./build.sh` builds `dist/Jellyfin.Plugin.Discover.dll` using Docker.
- Pushing a tag such as `v1.0.1` builds that version, publishes it and adds it to the catalog.
