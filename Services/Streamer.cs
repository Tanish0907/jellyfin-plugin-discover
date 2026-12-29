using System.Collections.Concurrent;
using System.Security.Cryptography;
using MediaBrowser.Controller;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Discover.Services;

public record StreamChoice(int Index, string Name);

/// <summary>What the page needs to know while a stream gets ready.</summary>
public class StreamState
{
    /// <summary>details, choose, buffering, checking, ready or problem.</summary>
    public string State { get; set; } = "details";
    public string? Message { get; set; }
    public double Percent { get; set; }
    public long Speed { get; set; }
    public int Seeds { get; set; }
    public int? File { get; set; }
    public bool Slow { get; set; }
    public string? ItemId { get; set; }
    public List<StreamChoice> Files { get; set; } = [];
}

/// <summary>A file inside a torrent, and where its bytes sit in the torrent's pieces.</summary>
public sealed class StreamFile
{
    public required string Tag { get; init; }
    public required string Token { get; init; }
    public required string Hash { get; init; }
    public required TorrentFile File { get; init; }
    public required long Offset { get; init; }
    public required long PieceSize { get; init; }
    public string Key => $"{Tag}-{File.Index}";
    public Task<MediaSourceInfo>? Probe { get; set; }
    public MediaSourceInfo? Source { get; set; }
    public DateTime Ready { get; set; }
}

/// <summary>Plays a torrent while it downloads: fetches it in order and only hands out bytes that have arrived.</summary>
public class Streamer(QbitClient qbit, DownloadStore store, IServerApplicationHost host, IMediaEncoder encoder, ILogger<Streamer> log)
{
    private readonly ConcurrentDictionary<string, StreamFile> _files = new();
    private readonly ConcurrentDictionary<string, (DateTime At, Task<byte[]> Pieces)> _pieces = new();
    private readonly object _probeLock = new();

    /// <summary>Changes whenever another stream becomes playable, so Jellyfin doesn't use an old list.</summary>
    public long Version { get; private set; } = DateTime.UtcNow.Ticks;

    public IEnumerable<(StreamFile File, Tracked Item)> Playable()
    {
        var items = store.All();
        return _files.Values.Where(f => f.Source is not null).Select(f => (f, items.FirstOrDefault(t => t.Tag == f.Tag)!)).Where(x => x.Item2 is not null);
    }

    public StreamFile? ByToken(string token, int index) => _files.Values.FirstOrDefault(f => f.File.Index == index
        && CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(f.Token), System.Text.Encoding.UTF8.GetBytes(token)));

    public void Forget(string tag)
    {
        foreach (var f in _files.Values.Where(f => f.Tag == tag).ToList()) _files.TryRemove(f.Key, out _);
        Version = DateTime.UtcNow.Ticks;
    }

    /// <summary>Moves a stream one step closer to playing. The page calls this every couple of seconds.</summary>
    public async Task<StreamState> Prepare(string tag, int? wanted, CancellationToken ct)
    {
        var item = store.All().FirstOrDefault(t => t.Tag == tag) ?? throw new DiscoverException("This download is no longer in Discover's list.");
        var tor = (await qbit.List(ct).ConfigureAwait(false)).FirstOrDefault(t => t.Tags.Contains(tag));
        var state = new StreamState();
        if (tor is null)
        {
            if (DateTime.UtcNow - item.Added > TimeSpan.FromMinutes(1)) throw new DiscoverException("This download is no longer in qBittorrent.");
            return state;
        }

        state.Speed = tor.Speed;
        state.Seeds = tor.Seeds;
        if (tor.State is "error" or "missingFiles") throw new DiscoverException("qBittorrent reports a problem with this download.");
        var files = tor.State.Contains("metaDL", StringComparison.OrdinalIgnoreCase) ? [] : await qbit.Files(tor.Hash, ct).ConfigureAwait(false);
        if (files.Count == 0) return state;

        var videos = files.Where(f => Importer.IsVideo(f.Name)).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (videos.Count == 0) throw new DiscoverException("There is no video in this download.");
        var largest = videos.MaxBy(f => f.Size)!;
        // Extras next to a film are much smaller than the film; episodes are all of a similar size.
        if (!Kinds.IsVideo(item.Kind)) throw new DiscoverException("Only films and shows can be streamed.");
        if (item.Kind != Kinds.Series) videos = videos.Where(f => f.Size > largest.Size * 0.4).ToList();
        state.Files = videos.Select(f => new StreamChoice(f.Index, Path.GetFileNameWithoutExtension(f.Name))).ToList();
        var index = wanted ?? item.StreamFile ?? (videos.Count == 1 ? videos[0].Index : item.Kind == "series"
            ? videos.FirstOrDefault(f => item.Episode is not null && ReleaseParser.EpisodeOf(Path.GetFileName(f.Name))?.Episode == item.Episode)?.Index : largest.Index);
        if (index is null) { state.State = "choose"; return state; }
        var file = videos.FirstOrDefault(f => f.Index == index) ?? throw new DiscoverException("That file isn't part of this download.");
        state.File = index;
        if (item.StreamFile != index)
        {
            // qBittorrent needs a moment to take this in, so the order is set on the next call.
            await Focus(item, tor, files, file, ct).ConfigureAwait(false);
            state.State = "buffering";
            return state;
        }

        if (file.Progress < 1)
        {
            await qbit.InOrder(tor, ct).ConfigureAwait(false);
            if (tor.State is "stoppedDL" or "pausedDL") await qbit.Act(tor.Hash, "resume", ct).ConfigureAwait(false);
        }

        var s = await Open(item, tor, files, file, ct).ConfigureAwait(false);
        if (s.Source is null)
        {
            var need = Math.Min(file.Size, Math.Max(12L << 20, Math.Min(file.Size / 50, 64L << 20)));
            var have = await Available(s, 0, ct).ConfigureAwait(false);
            var tail = await Available(s, Math.Max(0, file.Size - 1), ct).ConfigureAwait(false) > 0;
            state.Percent = Math.Min(tail ? 1 : 0.95, (double)have / need);
            if (have < need || !tail)
            {
                state.State = "buffering";
                return state;
            }

            state.State = "checking";
            Task<MediaSourceInfo> probe;
            lock (_probeLock) probe = s.Probe ??= Task.Run(() => Probe(s, item), CancellationToken.None);
            if (!probe.IsCompleted) return state;
            try { s.Source = await probe.ConfigureAwait(false); s.Ready = DateTime.UtcNow; Version = s.Ready.Ticks; }
            catch (Exception e)
            {
                s.Probe = null;
                log.LogWarning(e, "Discover could not read {Title} for streaming", item.Title);
                throw new DiscoverException("Jellyfin can't read this video yet. Try again in a minute, or let it finish downloading.");
            }
        }

        state.State = "ready";
        state.Percent = 1;
        var perSecond = s.Source.RunTimeTicks is > 0 ? file.Size / TimeSpan.FromTicks(s.Source.RunTimeTicks.Value).TotalSeconds : 0;
        state.Slow = tor.Progress < 1 && file.Progress < 1 && tor.Speed < perSecond;
        return state;
    }

    /// <summary>In a season pack, downloads only the chosen episode first. <see cref="Release"/> brings the rest back.</summary>
    private async Task Focus(Tracked item, Torrent tor, List<TorrentFile> files, TorrentFile file, CancellationToken ct)
    {
        var held = item.HeldFiles ?? [];
        var hold = file.Progress >= 1 ? [] : files.Where(f => f.Index != file.Index && f.Progress < 1 && (f.Wanted || held.Contains(f.Index))).Select(f => f.Index).ToList();
        // Remember first: if Jellyfin stops half-way, the held files are still brought back later.
        store.Change(l =>
        {
            if (l.FirstOrDefault(x => x.Tag == item.Tag) is { } t) { t.StreamFile = file.Index; t.HeldFiles = held.Union(hold).ToList(); }
        });
        await qbit.EndsOff(tor, ct).ConfigureAwait(false);
        await qbit.Priority(tor.Hash, [file.Index], 1, ct).ConfigureAwait(false);
        if (hold.Count > 0) await qbit.Priority(tor.Hash, hold, 0, ct).ConfigureAwait(false);
    }

    /// <summary>Once a streamed episode is complete, downloads the rest of its pack.</summary>
    public async Task Release(CancellationToken ct)
    {
        var waiting = store.All().Where(t => t.HeldFiles is { Count: > 0 }).ToList();
        if (waiting.Count == 0) return;
        var torrents = await qbit.List(ct).ConfigureAwait(false);
        foreach (var t in waiting)
        {
            var tor = torrents.FirstOrDefault(x => x.Tags.Contains(t.Tag));
            if (tor is null) continue;
            var files = await qbit.Files(tor.Hash, ct).ConfigureAwait(false);
            if (files.FirstOrDefault(f => f.Index == t.StreamFile) is { Progress: < 1 }) continue;
            var asleep = files.Where(f => !f.Wanted && t.HeldFiles!.Contains(f.Index)).Select(f => f.Index).ToList();
            if (asleep.Count > 0) { await qbit.Priority(tor.Hash, asleep, 1, ct).ConfigureAwait(false); continue; }

            // Only cleared on a later round, when qBittorrent counts these files again. Until then the pack looks finished, and would be added without them.
            store.Change(l => { if (l.FirstOrDefault(x => x.Tag == t.Tag) is { } c) c.HeldFiles = null; });
        }
    }

    private async Task<StreamFile> Open(Tracked item, Torrent tor, List<TorrentFile> files, TorrentFile file, CancellationToken ct)
    {
        if (_files.TryGetValue($"{item.Tag}-{file.Index}", out var known)) return known;
        var piece = await qbit.PieceSize(tor.Hash, ct).ConfigureAwait(false);
        var offset = files.Where(f => f.Index < file.Index).Sum(f => f.Size);
        // Newer torrents start every file on a fresh piece, with padding qBittorrent doesn't list.
        if (offset / piece != file.FirstPiece) offset = file.FirstPiece * piece;
        return _files.GetOrAdd($"{item.Tag}-{file.Index}", new StreamFile
        {
            Tag = item.Tag, Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)), Hash = tor.Hash, File = file, Offset = offset, PieceSize = piece
        });
    }

    private Task<byte[]> Pieces(string hash)
    {
        // Every reader shares one request a second. Not tied to one reader's cancellation.
        lock (_pieces)
        {
            if (_pieces.TryGetValue(hash, out var p) && !p.Pieces.IsFaulted && !p.Pieces.IsCanceled && DateTime.UtcNow - p.At < TimeSpan.FromSeconds(1)) return p.Pieces;
            var fresh = qbit.PieceStates(hash, CancellationToken.None);
            _pieces[hash] = (DateTime.UtcNow, fresh);
            return fresh;
        }
    }

    /// <summary>How many bytes in a row have been downloaded and checked, starting at <paramref name="position"/>.</summary>
    public async Task<long> Available(StreamFile f, long position, CancellationToken ct)
    {
        var pieces = await Pieces(f.Hash).WaitAsync(ct).ConfigureAwait(false);
        var first = (f.Offset + position) / f.PieceSize;
        var i = first;
        while (i < pieces.Length && pieces[i] == 2 && i * f.PieceSize < f.Offset + f.File.Size) i++;
        return i == first ? 0 : Math.Min(f.File.Size, (i * f.PieceSize) - f.Offset) - position;
    }

    /// <summary>Copies part of the file, waiting at any gap until qBittorrent has filled it.</summary>
    public async Task Copy(StreamFile f, long from, long count, Stream to, CancellationToken ct)
    {
        // Large reads: the drive and its NTFS driver are far quicker with few big reads than many small ones.
        var buffer = new byte[1024 * 1024];
        FileStream? file = null;
        try
        {
            while (count > 0)
            {
                var ready = Math.Min(count, await Available(f, from, ct).ConfigureAwait(false));
                if (ready <= 0) { await Task.Delay(1000, ct).ConfigureAwait(false); continue; }
                while (ready > 0)
                {
                    file ??= await OpenOnDisk(f, ct).ConfigureAwait(false);
                    var n = 0;
                    // A piece can be reported a moment before it reaches the disk, where it still reads as empty.
                    for (var attempt = 0; attempt < 6; attempt++)
                    {
                        file.Position = from;
                        n = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(ready, buffer.Length)), ct).ConfigureAwait(false);
                        if (n > 0 && buffer.AsSpan(0, n).ContainsAnyExcept((byte)0)) break;
                        await Task.Delay(300, ct).ConfigureAwait(false);
                    }

                    if (n == 0) { await file.DisposeAsync().ConfigureAwait(false); file = null; break; }
                    await to.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    from += n; count -= n; ready -= n;
                }
            }
        }
        finally { if (file is not null) await file.DisposeAsync().ConfigureAwait(false); }
    }

    private async Task<FileStream> OpenOnDisk(StreamFile f, CancellationToken ct)
    {
        // qBittorrent may keep unfinished files in another folder or with a .!qB ending, and renames them when done.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var tor = (await qbit.List(ct).ConfigureAwait(false)).FirstOrDefault(t => t.Hash == f.Hash) ?? throw new IOException("The download was removed.");
            var name = (await qbit.Files(f.Hash, ct).ConfigureAwait(false)).FirstOrDefault(x => x.Index == f.File.Index)?.Name ?? f.File.Name;
            foreach (var folder in new[] { tor.DownloadPath, tor.SavePath }.Where(p => p.Length > 0))
            {
                var path = Importer.Local(folder, name);
                foreach (var p in new[] { path, path + ".!qB" })
                    if (File.Exists(p)) return new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, true);
            }

            await Task.Delay(1000, ct).ConfigureAwait(false);
        }

        throw new IOException("Jellyfin can't see the file. Check the download folders in Discover settings.");
    }

    private Task<MediaSourceInfo> Probe(StreamFile f, Tracked item) =>
        StreamProbe.Run(encoder, $"{host.GetApiUrlForLocalAccess(null, false).TrimEnd('/')}/DiscoverPlugin/Stream/{f.Token}/{f.File.Index}", item.Release, f.File.Name, f.File.Size, TimeSpan.FromMinutes(2));
}

/// <summary>Reads a stream's tracks through ffmpeg and describes it to Jellyfin as something it must always convert.</summary>
public static class StreamProbe
{
    /// <summary>ffmpeg's own demuxer name for the file, since Jellyfin passes the container to ffmpeg as <c>-f</c>.</summary>
    public static string InputFormat(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" or ".mov" => "mov",
        ".avi" => "avi",
        ".ts" or ".m2ts" => "mpegts",
        ".wmv" => "asf",
        _ => "matroska"
    };

    public static async Task<MediaSourceInfo> Run(IMediaEncoder encoder, string url, string name, string fileName, long size, TimeSpan timeout)
    {
        var source = new MediaSourceInfo { Path = url, Protocol = MediaProtocol.Http, IsRemote = true, Name = name };
        using var limit = new CancellationTokenSource(timeout);
        var info = await encoder.GetMediaInfo(new MediaInfoRequest { MediaSource = source, MediaType = DlnaProfileType.Video, ExtractChapters = false }, limit.Token).ConfigureAwait(false);
        var streams = info.MediaStreams ?? [];
        if (streams.All(x => x.Type != MediaStreamType.Video)) throw new InvalidDataException("No video track was found.");
        return new MediaSourceInfo
        {
            Path = url, Protocol = MediaProtocol.Http, IsRemote = true, Name = name,
            // Jellyfin hands the container to ffmpeg as its input format, so it must be a real one. Direct play and
            // direct stream are switched off below, which still makes every app ask the server to repackage the video.
            Container = InputFormat(fileName), Bitrate = info.Bitrate, RunTimeTicks = info.RunTimeTicks, Size = size,
            // Reading text subtitles means reading the whole file, which would stall until the download ends.
            MediaStreams = streams.Where(x => x.Type is MediaStreamType.Video or MediaStreamType.Audio || (x.Type == MediaStreamType.Subtitle && !x.IsTextSubtitleStream)).ToList(),
            SupportsDirectPlay = false, SupportsDirectStream = false, SupportsTranscoding = true, SupportsProbing = false
        };
    }
}
