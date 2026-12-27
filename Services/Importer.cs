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

public class Tracked
{
    public string Tag { get; set; } = string.Empty;
    public string Kind { get; set; } = "movie";
    public string Title { get; set; } = string.Empty;
    public int? Year { get; set; }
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
}

/// <summary>Links finished downloads into the library under names Jellyfin can identify exactly.</summary>
public partial class Importer(QbitClient qbit, DownloadStore store, ILibraryManager library, ILibraryMonitor monitor, ILogger<Importer> log)
{
    private static readonly HashSet<string> Video = new(StringComparer.OrdinalIgnoreCase) { ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".ts", ".m2ts", ".webm", ".wmv" };
    private static readonly HashSet<string> Subs = new(StringComparer.OrdinalIgnoreCase) { ".srt", ".ass", ".ssa", ".vtt", ".sub", ".idx" };

    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int HardLink([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);

    public BaseItem? InLibrary(string kind, string tmdbId) => library.GetItemList(new InternalItemsQuery
    {
        IncludeItemTypes = [kind == "series" ? BaseItemKind.Series : BaseItemKind.Movie], Recursive = true, IsVirtualItem = false
    }).FirstOrDefault(i => i.GetProviderId(MetadataProvider.Tmdb) == tmdbId);

    public static bool IsVideo(string name) => Video.Contains(Path.GetExtension(name)) && !SampleName().IsMatch(name);

    /// <summary>Turns a path from qBittorrent into the same file as Jellyfin sees it. Refuses anything outside the download folder.</summary>
    public static string Local(string folder, string name)
    {
        var c = Plugin.Instance!.Configuration;
        var remote = Path.GetFullPath(Path.Combine(folder, name));
        var remoteRoot = Path.GetFullPath(c.QbitDownloadPath).TrimEnd('/') + "/";
        if (!remote.StartsWith(remoteRoot, StringComparison.Ordinal)) throw new DiscoverException("The download is outside the folder set in Discover settings.");
        return Path.GetFullPath(c.LocalDownloadPath).TrimEnd('/') + "/" + remote[remoteRoot.Length..];
    }

    public async Task Run(CancellationToken ct)
    {
        var waiting = store.All().Where(t => t.Status == "downloading" && t.HeldFiles is not { Count: > 0 }).ToList();
        if (waiting.Count == 0 || !Plugin.Instance!.Configuration.AutoImport) return;
        var torrents = await qbit.List(ct).ConfigureAwait(false);
        foreach (var t in waiting)
        {
            var tor = torrents.FirstOrDefault(x => x.Tags.Contains(t.Tag));
            if (tor is null || tor.Progress < 1 || tor.State is "moving" or "metaDL" or "forcedMetaDL" || tor.State.StartsWith("checking", StringComparison.Ordinal)) continue;
            string status = "imported", path = string.Empty;
            string? message = null;
            try { path = Import(t, tor, await qbit.Files(tor.Hash, ct).ConfigureAwait(false)); }
            catch (Exception e) when (e is DiscoverException or IOException or UnauthorizedAccessException)
            {
                status = "attention";
                message = e.Message;
                log.LogWarning("Discover could not add {Title} to the library: {Reason}", t.Title, e.Message);
            }

            store.Change(l =>
            {
                if (l.FirstOrDefault(x => x.Tag == t.Tag) is { } s) { s.Status = status; s.Message = message; s.LibraryPath = path; }
            });
            if (status != "imported") continue;

            // A change notice only works inside a library that has been scanned before; otherwise ask for a scan.
            if (library.FindByPath(Path.GetDirectoryName(path)!, true) is null) library.QueueLibraryScan();
            else monitor.ReportFileSystemChanged(path);
        }
    }

    private string Import(Tracked t, Torrent tor, List<TorrentFile> files)
    {
        var c = Plugin.Instance!.Configuration;
        string Local(string name) => Importer.Local(tor.SavePath, name);

        var wanted = files.Where(f => f.Wanted).ToList();
        var videos = wanted.Where(f => IsVideo(f.Name)).OrderByDescending(f => f.Size).ToList();
        if (videos.Count == 0) throw new DiscoverException("No video file was found in this download.");
        var name = Clean($"{t.Title}{(t.Year is null ? string.Empty : $" ({t.Year})")} [tmdbid-{t.TmdbId}]");

        if (t.Kind != "series")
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
            return folder;
        }

        // Add to the show's existing folder when there is one, so it isn't listed twice.
        var existing = InLibrary("series", t.TmdbId)?.Path;
        var show = existing is not null && Directory.Exists(existing) ? existing : Path.Combine(c.ShowsPath, name);
        var linked = 0;
        foreach (var f in wanted.Where(f => videos.Contains(f) || Subs.Contains(Path.GetExtension(f.Name))))
        {
            var file = Path.GetFileName(f.Name);
            var ep = ReleaseParser.EpisodeOf(file);
            if (ep is null) continue;
            var target = Path.Combine(show, $"Season {ep.Value.Season:00}", Clean(file));
            Link(Local(f.Name), target);
            if (videos.Contains(f)) linked++;
        }

        if (linked == 0) throw new DiscoverException("The episode numbers couldn't be read from the file names, so it was left in Downloads.");
        return show;
    }

    private static void Link(string from, string to)
    {
        if (!File.Exists(from)) throw new DiscoverException("Jellyfin can't see the finished file. Check the download folders in Discover settings.");
        if (File.Exists(to)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (HardLink(from, to) != 0) throw new DiscoverException($"The file couldn't be linked into the library (error {Marshal.GetLastPInvokeError()}). Downloads and the library must be on the same drive.");
    }

    private static string Clean(string s) => Spaces().Replace(Illegal().Replace(s, " "), " ").Trim().TrimEnd('.');

    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1f]")] private static partial Regex Illegal();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"(^|[^a-z])(sample|trailer|featurette)s?([^a-z]|$)", RegexOptions.IgnoreCase)] private static partial Regex SampleName();
}

public class ImportWorker(Importer importer, Streamer streamer, ILogger<ImportWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);
            try { await streamer.Release(stoppingToken).ConfigureAwait(false); await importer.Run(stoppingToken).ConfigureAwait(false); }
            catch (DiscoverException) { }
            catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested) { log.LogWarning(e, "Discover import check failed"); }
        }
    }
}
