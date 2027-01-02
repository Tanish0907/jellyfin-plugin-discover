# Discover for Jellyfin

Search for a **movie, show, album or book** inside Jellyfin, pick a release found by Jackett, and either
**stream it straight away** or download it with qBittorrent. Finished downloads are linked into your library under
names Jellyfin identifies exactly, e.g. `Coco (2017) [tmdbid-354912]`, so artwork and metadata come out right.

You need Jellyfin 12.4, [Jackett](https://github.com/Jackett/Jackett) and qBittorrent. Only Jellyfin administrators can use Discover.

## What it does

- **Movies and shows:** search TMDb, see artwork, details and cast, then pick a release. Season packs and single episodes both work.
- **Music:** albums are found on MusicBrainz, or type `Artist - Album` to search releases directly. FLAC, MP3 and so on are tagged.
- **Books:** type a title, or `Author - Title`. Only real book files are listed (EPUB, PDF, MOBI, AZW3, FB2, DjVu and comics). Audiobooks and other files are left out, and anything that isn't a book inside a download is skipped.
- **Streaming:** watch films and episodes while they download, with fast start and seeking (see [Streaming](#streaming)).
- **GPU compression (optional):** re-encodes finished H.264 and remux videos to HEVC on the graphics card, usually 40–60% smaller.
- **Faster downloads:** keep unfinished downloads on an SSD, and qBittorrent moves them to your library drive when they finish.

## Install

1. In Jellyfin, open **Dashboard > Plugins**, go to the plugin repositories and add this address:

   ```
   https://raw.githubusercontent.com/Tanish0907/jellyfin-plugin-discover/main/manifest.json
   ```
2. Find **Discover** in the plugin catalog and click **Install**.
3. Restart Jellyfin.

New versions then show up in Jellyfin like any other plugin update.

**By hand instead:** download the zip from [Releases](https://github.com/Tanish0907/jellyfin-plugin-discover/releases),
unpack all of its files into `<jellyfin data>/plugins/Discover/` and restart Jellyfin.

## Set up

Open **Dashboard > Discover** and click the gear icon.

| Setting | What to enter |
| --- | --- |
| Jackett address and API key | The key is at the top right of Jackett's page |
| qBittorrent address and sign-in | Your Web UI username and password |
| Folders | Downloads, Movies, Shows, Music and Books, as Jellyfin sees them |
| Unfinished downloads folder *(optional)* | A folder on an SSD, as qBittorrent and as Jellyfin see it |
| Streaming | The built-in engine switch and its port (default 6882) |
| GPU compression *(optional)* | Encoder (NVIDIA, Intel, AMD or CPU) and quality (26 suits most films) |

Click **Save and test**. Each line should get a green tick.

The default addresses, `http://jackett:9117` and `http://qbittorrent:8080`, work when all three run in the same
Docker network. The API key and password are stored as plain text in the plugin's settings file.

### Example Docker setup

```yaml
services:
  jellyfin:
    image: lscr.io/linuxserver/jellyfin:latest
    ports: ["8096:8096", "6882:6882", "6882:6882/udp"]   # 6882: Discover's streaming engine
    devices: ["/dev/dri:/dev/dri"]                        # GPU transcoding and compression (Intel/AMD); NVIDIA: nvidia.com/gpu=all
    volumes:
      - ./jellyfin/config:/config
      - /path/to/media:/media                             # Movies, Shows, Music, Books, Downloads
      - /path/on/ssd/incomplete:/incomplete               # unfinished downloads
  qbittorrent:
    image: lscr.io/linuxserver/qbittorrent:latest
    ports: ["8080:8080", "6881:6881", "6881:6881/udp"]
    volumes:
      - ./qbittorrent/config:/config                      # keep this on an SSD too
      - /path/to/media/Downloads:/downloads
      - /path/on/ssd/incomplete:/incomplete
  jackett:
    image: lscr.io/linuxserver/jackett:latest
    ports: ["9117:9117"]
    volumes: ["./jackett/config:/config"]
```

With this layout, set the unfinished downloads folder to `/incomplete` in both fields, and turn on
**Keep incomplete torrents in** `/incomplete` in qBittorrent's settings.

## Recommendations on the home page

**For You** is a second plugin in the same catalog. Install it next to Discover and restart Jellyfin.

- **Featured banner:** a large banner rotates between new suggestions and titles you own, with artwork, logo and a play button.
- **Rows on the home page:** *Recommended for you*, *Because you watched …*, *In your library, not watched yet* and *Trending this week*.
- **Based on you:** favorites and recent viewing count most. Until there is enough of that, it uses what is in your library.
- **Discover without the dashboard:** click a title, or **Discover** in the top bar, and it opens on top of the page you are on.
- **New on every refresh:** reload the page for a different mix. What you just saw is held back.
- **Not interested:** the × on a poster hides that title for you.
- **Who sees what:** suggestions to download are for administrators, like Discover itself. Everyone else gets a banner and a row from the library.

It shows in browsers and in apps that use Jellyfin's web page. Apps with their own home screen, such as Android TV, don't show it.
To find suggestions, the TMDb ids of some of your titles are sent to [TMDb](https://www.themoviedb.org), without anything about who you are.

Jellyfin has no official way to add home page rows, so the plugin adds a small script to the page as it is sent. No Jellyfin files are changed.

## Captions

**Captions** is a third plugin in the same catalog. It finds captions for the movies and shows in your library. Install it and restart Jellyfin. There is nothing to set up and no account to make.

- **On a title's page**, the CC button lists what was found in your language, best match first. "Made for your file" means the timing fits your exact video.
- **While watching**, the "Find captions" button adds captions and carries on from the same moment.
- **On a show or season page**, the CC button gets captions for every episode that has none in that language.

It also works as a source in Jellyfin's own "Edit subtitles" window. To get captions automatically, choose languages under "Subtitle Downloads" in a library's settings, and Jellyfin's "Download missing subtitles" task does the rest.

Captions are saved the way your library is set up, next to the video or in Jellyfin's own folder. The button is shown to administrators and to users who may manage subtitles. It is for titles in your library, not for videos streamed with Discover.

The captions come from OpenSubtitles through the free service made for Stremio. To search, the plugin sends that service the title's IMDb number and a fingerprint of the video file; a title without an IMDb number is first looked up by name.

## Books

**Books** is a fourth plugin in the same catalog. It replaces Jellyfin's book reader and adds shelves to the Books page. Install it and restart Jellyfin.

**The reader** opens EPUB books, comics (CBZ, CBR, CB7) and PDFs. MOBI and AZW3 can't be read in a browser, so those are offered as a download.

- **All of them:** your place is kept per person and shared between devices, with bookmarks, four colour themes, full screen, and the next book in the series at the end.
- **EPUB:** pages or scrolling, one or two pages side by side, text size, font, spacing and margins. Search inside the book, highlight text and add notes, and see how much time is left.
- **Comics:** one page, two pages or one long strip, zoom, and right-to-left reading, which is set by itself for manga.
- **PDF:** contents, search and dark pages.

Keys: arrows or Space turn pages, `B` bookmarks, `T` opens the contents, `/` searches, `+` and `-` change the size, `F` is full screen, `Esc` closes.

**The Books page** starts with what you are reading and the next book in each series, followed by recommendations based on your library and your reading. They change on every visit, and the cross on a cover hides a title for good. Administrators who also have Discover 1.5 or later can click a title to download it.

To find recommendations, your Jellyfin server sends titles and authors from your library to [Open Library](https://openlibrary.org), and the names of comic series to [AniList](https://anilist.co). Covers are loaded from those sites by your browser.

## The Classic Red skin

[`skin/classic-red.css`](skin/classic-red.css) gives Jellyfin a dark, streaming-service look: full-screen artwork on movie and
show pages, a see-through top bar with a short menu (Home, your libraries, My List), and red buttons and progress bars.
My List is Jellyfin's Favorites. It goes well with For You's banner, and works without the plugins too.

1. Open the file and copy all of it.
2. In Jellyfin, open **Dashboard > Branding**, paste it into **Custom CSS** and save.
3. Reload the page twice. Jellyfin shows its saved copy of the styling first.

To remove it, clear that box. The dashboard keeps Jellyfin's own look, and so do apps with their own design, such as Android TV.

## Streaming

Click **Stream** on a release, or **Watch** on something that is already downloading in qBittorrent.

**Built-in engine (default).** Discover runs its own torrent engine ([MonoTorrent](https://github.com/alanmcgovern/monotorrent))
inside Jellyfin. It fetches the pieces right where you are watching, so the video starts after a few megabytes and
seeking jumps straight to the new position. Files are written to `discover-stream` inside the unfinished downloads
folder. Once a stream is fully downloaded and nobody has watched it for two minutes, it is handed to qBittorrent, which
checks the files, keeps seeding, moves them to Downloads and lets Discover add them to the library.

**Through qBittorrent.** Turn off *Stream with the built-in torrent engine* to stream the older way: qBittorrent
downloads the video in order and it plays once the start has arrived. Jumping ahead waits for the download to get there.

- **Speed:** the download has to be at least as fast as the video plays. Discover tells you when it isn't.
- **Connections:** the built-in engine uses TCP only (no µTP). On networks that block incoming connections it may reach
  fewer peers than qBittorrent. Publish its port from the container, and switch it off if streams start slowly.
- **Season packs:** pick an episode first. It is downloaded before the others.
- **Subtitles:** text subtitles inside the video are only available after the download finishes.
- **Server load:** the server always repackages the stream, and converts it if your device can't play the format.
  Hardware transcoding (NVENC, Quick Sync, VA-API) in Jellyfin's playback settings makes this cheap.
- **Other apps:** running streams also show up for administrators as a channel called "Discover streams".

Some private trackers don't allow downloading in order or streaming clients, so check their rules first.

## TV app and launcher
`TvApp/` is an Android TV and Google TV app, for TVs with Android 6 or later. TV apps can't show the plugins' web pages, so this one has its own screens for them:
For You on the home screen, Discover search and streaming, and a **Find captions** button. It also plays your library and lists the TV's other apps.

- **Install:** download [ClassicRedTV-1.0.1.apk](https://github.com/Tanish0907/jellyfin-plugin-discover/releases/download/tv-v1.0.1/ClassicRedTV-1.0.1.apk) on the TV and allow installs from unknown sources.
- **Sign in:** pick your server, then approve the code with Quick Connect on your phone, or type a password.
- **Use it as the home screen:** Settings > **Use as home screen**. Most TVs keep the Home button for their own screen until you turn on "Classic Red TV home button" under Accessibility.
  Android shows its standard warning about reading text there. The service can't read the screen or what you type: it is only told when the TV's own home screen opens.
- **Not included:** photos, music, books and live TV.

To build it: `cd TvApp && gradle assembleRelease` with JDK 17 and Android SDK 36. Set `TV_SIGNING` to a properties file with `store`, `password` and `alias` to sign it with your own key.

## GPU compression

When on, each finished film or episode that isn't already HEVC or AV1 (and every remux) is re-encoded with ffmpeg on
the graphics card, one at a time. The new file replaces the library copy only if it is at least 10% smaller. The
original download is never touched so it keeps seeding, which means the space is only freed once you remove the
torrent from qBittorrent. Progress shows in **Downloads**.

## Good to know

- Linking needs downloads and libraries on the same drive. Files are not copied, moved or deleted.
- Packs with several films, and episodes whose numbers can't be read, stay in Downloads and are marked for attention.
- Music goes to `Music/Artist/Album (Year)/`, books to `Books/Author/Title/`.
- **TMDb blocked?** Some networks reset connections to `api.themoviedb.org`. Discover then searches `api.tmdb.org`
  instead. For library metadata, point `api.themoviedb.org` at one of `api.tmdb.org`'s addresses with Docker's `extra_hosts`.

## Build and release

- `./build.sh` builds the plugin into `dist/` using Docker: `Jellyfin.Plugin.Discover.dll` plus the MonoTorrent
  libraries it ships with. Copy all of them into the plugin folder.
- Pushing a tag such as `v1.3.1` builds that version, publishes a release zip and adds it to the catalog.
