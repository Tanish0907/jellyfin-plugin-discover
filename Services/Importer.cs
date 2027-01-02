using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Discover.Services;

public static class Kinds
{
    public const string Movie = "movie", Series = "series", Music = "music", Book = "book";

    public static string Of(string? k) => k switch { Series => Series, Music => Music, Book => Book, _ => Movie };

    public static bool IsVideo(string k) => k is Movie or Series;
}

public class Tracked
{
    public string Tag { get; set; } = string.Empty;
    public string Kind { get; set; } = Kinds.Movie;
    public string Title { get; set; } = string.Empty;

    /// <summary>Artist for music, author for books.</summary>
    public string? Artist { get; set; }
    public int? Year { get; set; }

    /// <summary>TMDb id for films and shows, MusicBrainz id for albums, empty for books.</summary>
    public string TmdbId { get; set; } = string.Empty;
    public int? Season { get; set; }
    public string? Poster { get; set; }
    public string Release { get; set; } = string.Empty;
    public DateTime Added { get; set; } = DateTime.UtcNow;

    /// <summary>downloading, imported or attention.</summary>
    public string Status { get; set; } = "downloading";
    public string? Message { get; set; }
    public string? LibraryPath { get; set; }

    /// <summary>The file chosen for streaming, and the files on hold until it is complete.</summary>
    public int? StreamFile { get; set; }
    public int? Episode { get; set; }
    public List<int>? HeldFiles { get; set; }

    /// <summary>"builtin" while the built-in engine streams it; empty once qBittorrent has it.</summary>
    public string? Engine { get; set; }

    /// <summary>GPU compression: null (not asked), waiting, running, done or failed.</summary>
    public string? Compress { get; set; }
    public List<string>? CompressFiles { get; set; }
    public double? CompressPercent { get; set; }
    public long? SavedBytes { get; set; }
}

public class DownloadStore
{
    private readonly object _lock = new();
    private List<Tracked>? _items;

    private static string FilePath => Path.Combine(Plugin.Instance!.DataFolderPath, "downloads.json");

    private List<Tracked> Items => _items ??= File.Exists(FilePath) ? JsonSerializer.Deserialize<List<Tracked>>(File.ReadAllText(FilePath)) ?? [] : [];

    public List<Tracked> All() { lock (_lock) return [.. Items]; }

    public void Change(Action<List<Tracked>> edit)
    {
        lock (_lock)
        {
            edit(Items);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Items));
            File.Move(tmp, FilePath, true);
        }
    }

    /// <summary>Progress updates that don't need to survive a restart are kept in memory only.</summary>
    public void Touch(string tag, Action<Tracked> edit) { lock (_lock) if (Items.FirstOrDefault(x => x.Tag == tag) is { } t) edit(t); }
}

/// <summary>Links finished downloads into the library under names Jellyfin can identify exactly.</summary>
public partial class Importer(QbitClient qbit, DownloadStore store, ILibraryManager library, ILibraryMonitor monitor, ILogger<Importer> log)
{
    private static readonly HashSet<string> Video = new(StringComparer.OrdinalIgnoreCase) { ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".ts", ".m2ts", ".webm", ".wmv" };
    private static readonly HashSet<string> Subs = new(StringComparer.OrdinalIgnoreCase) { ".srt", ".ass", ".ssa", ".vtt", ".sub", ".idx" };
    private static readonly HashSet<string> Audio = new(StringComparer.OrdinalIgnoreCase) { ".flac", ".mp3", ".m4a", ".aac", ".ogg", ".oga", ".opus", ".wav", ".alac", ".ape", ".wv", ".dsf", ".dff", ".aiff", ".wma" };
    private static readonly HashSet<string> AudioExtras = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".cue", ".log", ".lrc" };
    private static readonly HashSet<string> Ebook = new(StringComparer.OrdinalIgnoreCase) { ".epub", ".pdf", ".mobi", ".azw", ".azw3", ".cbz", ".cbr", ".cb7", ".fb2", ".djvu" };
    private readonly HashSet<string> _checked = [];

    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int HardLink([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);

    public BaseItem? InLibrary(string kind, string id)
    {
        if (string.IsNullOrEmpty(id) || kind == Kinds.Book) return null;
        if (kind == Kinds.Music)
        {
            return library.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.MusicAlbum], Recursive = true, IsVirtualItem = false })
                .FirstOrDefault(i => i.GetProviderId(MetadataProvider.MusicBrainzReleaseGroup) == id || i.GetProviderId(MetadataProvider.MusicBrainzAlbum) == id);
        }

        return library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [kind == Kinds.Series ? BaseItemKind.Series : BaseItemKind.Movie], Recursive = true, IsVirtualItem = false
        }).FirstOrDefault(i => i.GetProviderId(MetadataProvider.Tmdb) == id);
    }

    public static bool IsVideo(string name) => Video.Contains(Path.GetExtension(name)) && !SampleName().IsMatch(name);

    /// <summary>Turns a path from qBittorrent into the same file as Jellyfin sees it. Refuses anything outside the download folders.</summary>
    public static string Local(string folder, string name)
    {
        var c = Plugin.Instance!.Configuration;
        var remote = Path.GetFullPath(Path.Combine(folder, name));
        foreach (var (from, to) in new[] { (c.QbitDownloadPath, c.LocalDownloadPath), (c.QbitIncompletePath, c.LocalIncompletePath) })
        {
            if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to)) continue;
            var root = Path.GetFullPath(from).TrimEnd('/') + "/";
            if (remote.StartsWith(root, StringComparison.Ordinal)) return Path.GetFullPath(to).TrimEnd('/') + "/" + remote[root.Length..];
        }

        throw new DiscoverException("The download is outside the folders set in Discover settings.");
    }

    public async Task Run(CancellationToken ct)
    {
        var waiting = store.All().Where(t => t.Status == "downloading" && t.HeldFiles is not { Count: > 0 } && t.Engine != TorrentEngine.Builtin).ToList();
        if (waiting.Count == 0 || !Plugin.Instance!.Configuration.AutoImport) return;
        var torrents = await qbit.List(ct).ConfigureAwait(false);
        foreach (var t in waiting)
        {
            var tor = torrents.FirstOrDefault(x => x.Tags.Contains(t.Tag));
            if (tor is not null && t.Kind == Kinds.Book && !await BooksOnly(t, tor, ct).ConfigureAwait(false)) continue;
            if (tor is null || tor.Progress < 1 || tor.State is "moving" or "metaDL" or "forcedMetaDL" || tor.State.StartsWith("checking", StringComparison.Ordinal)) continue;
            string status = "imported", path = string.Empty;
            string? message = null;
            List<string> videos = [];
            try { (path, videos) = Import(t, tor, await qbit.Files(tor.Hash, ct).ConfigureAwait(false)); }
            catch (Exception e) when (e is DiscoverException or IOException or UnauthorizedAccessException)
            {
                status = "attention";
                message = e.Message;
                log.LogWarning("Discover could not add {Title} to the library: {Reason}", t.Title, e.Message);
            }

            var compress = status == "imported" && Compressor.Wants(t, tor.Name) && videos.Count > 0;
            store.Change(l =>
            {
                if (l.FirstOrDefault(x => x.Tag == t.Tag) is not { } s) return;
                s.Status = status; s.Message = message; s.LibraryPath = path;
                if (compress) { s.Compress = "waiting"; s.CompressFiles = videos; s.CompressPercent = 0; }
            });
            if (status != "imported") continue;
            Announce(path);
        }
    }

    /// <summary>As soon as the file list is known, everything that isn't a book is skipped. A download without any book is stopped.</summary>
    private async Task<bool> BooksOnly(Tracked t, Torrent tor, CancellationToken ct)
    {
        if (_checked.Contains(t.Tag) || tor.State is "metaDL" or "forcedMetaDL") return true;
        var files = await qbit.Files(tor.Hash, ct).ConfigureAwait(false);
        if (files.Count == 0) return true;
        _checked.Add(t.Tag);
        bool Keep(TorrentFile f) => Ebook.Contains(Path.GetExtension(f.Name)) || Path.GetExtension(f.Name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".opf";
        if (!files.Any(f => Ebook.Contains(Path.GetExtension(f.Name))))
        {
            await qbit.Act(tor.Hash, "pause", ct).ConfigureAwait(false);
            store.Change(l => { if (l.FirstOrDefault(x => x.Tag == t.Tag) is { } s) { s.Status = "attention"; s.Message = "This download holds no book files, so it was stopped. Remove it and try another release."; } });
            log.LogInformation("Stopped {Release}: it holds no book files", t.Release);
            return false;
        }

        var skip = files.Where(f => f.Wanted && !Keep(f)).Select(f => f.Index).ToList();
        if (skip.Count > 0) await qbit.Priority(tor.Hash, skip, 0, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>A change notice only works inside a library that has been scanned before; otherwise ask for a scan.</summary>
    public void Announce(string path)
    {
        var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path)!;
        if (library.FindByPath(dir, true) is null && library.FindByPath(Path.GetDirectoryName(dir)!, true) is null) library.QueueLibraryScan();
        else monitor.ReportFileSystemChanged(path);
    }

    /// <summary>Returns the folder added to the library, and the video files linked into it.</summary>
    private (string Folder, List<string> Videos) Import(Tracked t, Torrent tor, List<TorrentFile> files)
    {
        var c = Plugin.Instance!.Configuration;
        string Local(string name) => Importer.Local(tor.SavePath, name);
        var wanted = files.Where(f => f.Wanted).ToList();

        if (t.Kind == Kinds.Music) return (ImportMusic(t, wanted, Local, c), []);
        if (t.Kind == Kinds.Book) return (ImportBook(t, wanted, Local, c), []);

        var videos = wanted.Where(f => IsVideo(f.Name)).OrderByDescending(f => f.Size).ToList();
        if (videos.Count == 0) throw new DiscoverException("No video file was found in this download.");
        var name = Clean($"{t.Title}{(t.Year is null ? string.Empty : $" ({t.Year})")} [tmdbid-{t.TmdbId}]");

        if (t.Kind != Kinds.Series)
        {
            if (videos.Count > 1 && videos[1].Size > videos[0].Size * 0.4) throw new DiscoverException("This download holds several films, so it was left in Downloads.");
            var folder = Path.Combine(c.MoviesPath, name);
            var target = Path.Combine(folder, name + Path.GetExtension(videos[0].Name).ToLowerInvariant());
            if (File.Exists(target) && new FileInfo(target).Length != videos[0].Size)
            {
                var version = ReleaseParser.Resolution(tor.Name);
                target = Path.Combine(folder, $"{name} - {(version.Length > 0 ? version : "Alternate")} {tor.Hash[..6]}{Path.GetExtension(videos[0].Name).ToLowerInvariant()}");
            }

            Link(Local(videos[0].Name), target);
            foreach (var s in wanted.Where(f => Subs.Contains(Path.GetExtension(f.Name))))
                Link(Local(s.Name), Path.Combine(folder, Path.GetFileNameWithoutExtension(target) + "." + Clean(Path.GetFileName(s.Name))));
            return (folder, [target]);
        }

        // Add to the show's existing folder when there is one, so it isn't listed twice.
        var existing = InLibrary(Kinds.Series, t.TmdbId)?.Path;
        var show = existing is not null && Directory.Exists(existing) ? existing : Path.Combine(c.ShowsPath, name);
        var linked = new List<string>();
        foreach (var f in wanted.Where(f => videos.Contains(f) || Subs.Contains(Path.GetExtension(f.Name))))
        {
            var file = Path.GetFileName(f.Name);
            var ep = ReleaseParser.EpisodeOf(file);
            if (ep is null) continue;
            var target = Path.Combine(show, $"Season {ep.Value.Season:00}", Clean(file));
            Link(Local(f.Name), target);
            if (videos.Contains(f)) linked.Add(target);
        }

        if (linked.Count == 0) throw new DiscoverException("The episode numbers couldn't be read from the file names, so it was left in Downloads.");
        return (show, linked);
    }

    /// <summary>Music goes to Artist/Album (Year)/, keeping disc folders, so Jellyfin and MusicBrainz can match it.</summary>
    private static string ImportMusic(Tracked t, List<TorrentFile> wanted, Func<string, string> local, PluginConfiguration c)
    {
        var tracks = wanted.Where(f => Audio.Contains(Path.GetExtension(f.Name))).ToList();
        if (tracks.Count == 0) throw new DiscoverException("No music files were found in this download.");
        var artist = Clean(string.IsNullOrWhiteSpace(t.Artist) ? "Unknown artist" : t.Artist);
        var album = Path.Combine(c.MusicPath, artist, Clean(t.Title + (t.Year is null ? string.Empty : $" ({t.Year})")));
        var keep = wanted.Where(f => tracks.Contains(f) || AudioExtras.Contains(Path.GetExtension(f.Name))).ToList();
        LinkTree(keep, album, local);
        return album;
    }

    /// <summary>Books go to Author/Title/. Only book files and their covers are added.</summary>
    private static string ImportBook(Tracked t, List<TorrentFile> wanted, Func<string, string> local, PluginConfiguration c)
    {
        var books = wanted.Where(f => Ebook.Contains(Path.GetExtension(f.Name))).ToList();
        if (books.Count == 0) throw new DiscoverException("No book files were found in this download.");
        var folder = string.IsNullOrWhiteSpace(t.Artist) ? Path.Combine(c.BooksPath, Clean(t.Title)) : Path.Combine(c.BooksPath, Clean(t.Artist), Clean(t.Title));
        var covers = wanted.Where(f => Path.GetExtension(f.Name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png").ToList();
        LinkTree([.. books, .. covers], folder, local);
        return folder;
    }

    /// <summary>Links files below <paramref name="root"/>, dropping the torrent's own top folder but keeping any below it.</summary>
    private static void LinkTree(List<TorrentFile> files, string root, Func<string, string> local)
    {
        var parts = files.Select(f => f.Name.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)).ToList();
        var top = parts.All(p => p.Length > 1) && parts.Select(p => p[0]).Distinct().Count() == 1 ? 1 : 0;
        for (var i = 0; i < files.Count; i++)
            Link(local(files[i].Name), Path.Combine([root, .. parts[i].Skip(top).Select(Clean)]));
    }

    private static void Link(string from, string to)
    {
        if (!File.Exists(from)) throw new DiscoverException("Jellyfin can't see the finished file. Check the download folders in Discover settings.");
        if (File.Exists(to)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (HardLink(from, to) != 0) throw new DiscoverException($"The file couldn't be linked into the library (error {Marshal.GetLastPInvokeError()}). Downloads and the library must be on the same drive.");
    }

    public static string Clean(string s) => Spaces().Replace(Illegal().Replace(s, " "), " ").Trim().TrimEnd('.');

    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1f]")] private static partial Regex Illegal();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"(^|[^a-z])(sample|trailer|featurette)s?([^a-z]|$)", RegexOptions.IgnoreCase)] private static partial Regex SampleName();
}

public class ImportWorker(Importer importer, Streamer streamer, TorrentEngine engine, ILogger<ImportWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var resumed = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            // Checked often: a finished download should reach the library quickly.
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken).ConfigureAwait(false);
            try
            {
                if (!resumed) { resumed = true; await engine.ResumeAll().ConfigureAwait(false); }
                await engine.HandOff(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested) { log.LogWarning(e, "Discover's torrent engine check failed"); }

            try { await streamer.Release(stoppingToken).ConfigureAwait(false); await importer.Run(stoppingToken).ConfigureAwait(false); }
            catch (DiscoverException) { }
            catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested) { log.LogWarning(e, "Discover import check failed"); }
        }
    }
}
