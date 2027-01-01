using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using MediaBrowser.Controller;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dto;
using Microsoft.Extensions.Logging;
using MonoTorrent;
using MonoTorrent.Client;

namespace Jellyfin.Plugin.Discover.Services;

/// <summary>A file of a torrent the built-in engine is streaming.</summary>
public sealed class EngineFile
{
    public required string Tag { get; init; }
    public required string Token { get; init; }
    public required int Index { get; init; }
    public required ITorrentManagerFile File { get; init; }
    public string Key => $"{Tag}-{Index}";
    public Task<MediaSourceInfo>? Probe { get; set; }
    public MediaSourceInfo? Source { get; set; }
    public DateTime Ready { get; set; }
}

/// <summary>
/// Streams torrents the way dedicated streaming apps do: a torrent engine inside Jellyfin that fetches the pieces
/// right where the player is reading, so playback starts after a few megabytes and seeking jumps straight there.
/// Once a stream is fully downloaded and nobody is watching it, it is handed to qBittorrent to seed and import.
/// </summary>
public sealed class TorrentEngine(DownloadStore store, QbitClient qbit, IServerApplicationHost host, IMediaEncoder encoder, ILogger<TorrentEngine> log) : IDisposable
{
    public const string Builtin = "builtin";

    /// <summary>Bytes at the start of the file that must arrive before the player is told to start.</summary>
    private const long StartBuffer = 6L << 20;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _turns = new();
    private readonly ConcurrentDictionary<string, TorrentManager> _managers = new();
    private readonly ConcurrentDictionary<string, EngineFile> _files = new();
    private readonly ConcurrentDictionary<string, (int Readers, DateTime Last)> _use = new();
    private readonly object _probeLock = new();
    private ClientEngine? _engine;

    public long Version { get; private set; } = DateTime.UtcNow.Ticks;

    private static PluginConfiguration Config => Plugin.Instance!.Configuration;

    private static string StateFolder => Path.Combine(Plugin.Instance!.DataFolderPath, "engine");

    /// <summary>Where streamed torrents are written, as Jellyfin sees it: the SSD folder when one is set.</summary>
    public static string SaveRoot => Path.Combine(string.IsNullOrWhiteSpace(Config.LocalIncompletePath) ? Config.LocalDownloadPath : Config.LocalIncompletePath, "discover-stream");

    /// <summary>The same folder as qBittorrent sees it, for the hand-off.</summary>
    private static string QbitRoot => (string.IsNullOrWhiteSpace(Config.QbitIncompletePath) ? Config.QbitDownloadPath : Config.QbitIncompletePath).TrimEnd('/') + "/discover-stream";

    public bool Running => _engine?.IsRunning == true;

    private async Task<ClientEngine> Engine()
    {
        if (_engine is { Disposed: false } e) return e;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_engine is { Disposed: false } again) return again;
            Directory.CreateDirectory(StateFolder);
            var port = Math.Clamp(Config.StreamPort, 1024, 65535);
            var settings = new EngineSettingsBuilder
            {
                CacheDirectory = StateFolder,
                ListenEndPoints = new Dictionary<string, IPEndPoint> { ["ipv4"] = new(IPAddress.Any, port) },
                DhtEndPoint = new IPEndPoint(IPAddress.Any, port),
                // Inside Docker there is no router to talk to; the port is published by the container instead.
                AllowPortForwarding = false,
                AutoSaveLoadDhtCache = true, AutoSaveLoadFastResume = true, AutoSaveLoadMagnetLinkMetadata = true,
                // Real file names from the start, so qBittorrent can take the files over as they are.
                UsePartialFiles = false,
                MaximumConnections = 400, MaximumHalfOpenConnections = 16, DiskCacheBytes = 32 << 20
            }.ToSettings();
            _engine = new ClientEngine(settings);
            _engine.CriticalException += (_, x) => log.LogError(x.Exception, "Discover's torrent engine hit an error");
            log.LogInformation("Discover started its torrent engine on port {Port}, saving to {Folder}", port, SaveRoot);
            return _engine;
        }
        finally { _gate.Release(); }
    }

    private static string SourcePath(string tag, string ext) => Path.Combine(StateFolder, tag + ext);

    /// <summary>Starts streaming a release. The magnet or .torrent is kept so the stream survives a restart.</summary>
    public async Task Add(string tag, string? magnet, byte[]? torrent)
    {
        Directory.CreateDirectory(StateFolder);
        if (torrent is not null) await File.WriteAllBytesAsync(SourcePath(tag, ".torrent"), torrent).ConfigureAwait(false);
        else if (magnet is not null) await File.WriteAllTextAsync(SourcePath(tag, ".magnet"), magnet).ConfigureAwait(false);
        else throw new DiscoverException("This release has no usable download link.");
        await Start(tag).ConfigureAwait(false);
    }

    private async Task<TorrentManager> Start(string tag)
    {
        if (_managers.TryGetValue(tag, out var known)) return known;
        var engine = await Engine().ConfigureAwait(false);
        var settings = new TorrentSettingsBuilder { MaximumConnections = 200, UploadSlots = 8, AllowDht = true, AllowPeerExchange = true, CreateContainingDirectory = true }.ToSettings();
        Directory.CreateDirectory(SaveRoot);
        TorrentManager m;
        try
        {
            if (File.Exists(SourcePath(tag, ".torrent"))) m = await engine.AddStreamingAsync(await MonoTorrent.Torrent.LoadAsync(SourcePath(tag, ".torrent")).ConfigureAwait(false), SaveRoot, settings).ConfigureAwait(false);
            else if (File.Exists(SourcePath(tag, ".magnet"))) m = await engine.AddStreamingAsync(MagnetLink.Parse(await File.ReadAllTextAsync(SourcePath(tag, ".magnet")).ConfigureAwait(false)), SaveRoot, settings).ConfigureAwait(false);
            else throw new DiscoverException("This stream's torrent was not kept. Remove it and start again.");
        }
        catch (TorrentException e) { throw new DiscoverException("The built-in engine couldn't open this torrent: " + e.Message); }

        m = _managers.GetOrAdd(tag, m);
        await m.StartAsync().ConfigureAwait(false);
        return m;
    }

    /// <summary>Brings back streams that were running before Jellyfin restarted.</summary>
    public async Task ResumeAll()
    {
        foreach (var t in store.All().Where(t => t.Engine == Builtin && t.Status == "downloading" && !_managers.ContainsKey(t.Tag)))
        {
            try { await Start(t.Tag).ConfigureAwait(false); }
            catch (Exception e) when (e is DiscoverException or IOException) { log.LogWarning("Discover could not resume the stream of {Title}: {Reason}", t.Title, e.Message); }
        }
    }

    public TorrentManager? Manager(string tag) => _managers.GetValueOrDefault(tag);

    /// <summary>Moves a stream one step closer to playing. The page calls this every couple of seconds.</summary>
    public async Task<StreamState> Prepare(string tag, int? wanted, CancellationToken ct)
    {
        var item = store.All().FirstOrDefault(t => t.Tag == tag) ?? throw new DiscoverException("This download is no longer in Discover's list.");
        var m = await Start(tag).ConfigureAwait(false);
        var state = new StreamState { Speed = m.Monitor.DownloadRate, Seeds = m.Peers.Seeds };
        if (m.State == TorrentState.Error) throw new DiscoverException("The built-in engine reports a problem with this download: " + m.Error?.Exception?.Message);
        if (!m.HasMetadata) return state;

        var all = m.Files.Select((f, i) => (File: f, Index: i)).ToList();
        var videos = all.Where(x => Importer.IsVideo(x.File.Path)).OrderBy(x => x.File.Path, StringComparer.OrdinalIgnoreCase).ToList();
        if (videos.Count == 0) throw new DiscoverException("There is no video in this download.");
        var largest = videos.MaxBy(x => x.File.Length);
        if (item.Kind != Kinds.Series) videos = videos.Where(x => x.File.Length > largest.File.Length * 0.4).ToList();
        state.Files = videos.Select(x => new StreamChoice(x.Index, Path.GetFileNameWithoutExtension(x.File.Path))).ToList();
        int? index = wanted ?? item.StreamFile;
        if (index is null && videos.Count == 1) index = videos[0].Index;
        else if (index is null && item.Kind != Kinds.Series) index = largest.Index;
        else if (index is null && item.Episode is not null)
            index = videos.Where(x => ReleaseParser.EpisodeOf(Path.GetFileName(x.File.Path))?.Episode == item.Episode).Select(x => (int?)x.Index).FirstOrDefault();
        if (index is null) { state.State = "choose"; return state; }
        var chosen = videos.FirstOrDefault(x => x.Index == index);
        if (chosen.File is null) throw new DiscoverException("That file isn't part of this download.");
        state.File = index;

        if (item.StreamFile != index)
        {
            // The chosen file first; the rest of a pack follows slowly so the whole torrent can still be imported.
            foreach (var (f, i) in all) await m.SetFilePriorityAsync(f, i == index ? Priority.Highest : Importer.IsVideo(f.Path) ? Priority.Low : Priority.Normal).ConfigureAwait(false);
            store.Change(l => { if (l.FirstOrDefault(x => x.Tag == tag) is { } t) t.StreamFile = index; });
        }

        var s = _files.GetOrAdd($"{tag}-{index}", _ => new EngineFile { Tag = tag, Index = index.Value, File = chosen.File, Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) });
        if (s.Source is null)
        {
            var have = Contiguous(m, s.File);
            var need = Math.Min(s.File.Length, StartBuffer);
            state.Percent = Math.Min(0.95, (double)have / need);
            Task<MediaSourceInfo> probe;
            // The probe reads through the stream below, which pulls in whatever it needs (including the file's end) at top priority.
            lock (_probeLock) probe = s.Probe ??= Task.Run(() => StreamProbe.Run(encoder, Url(s), item.Release, s.File.Path, s.File.Length, TimeSpan.FromMinutes(4)), CancellationToken.None);
            state.State = have >= need ? "checking" : "buffering";
            if (!probe.IsCompleted) return state;
            try { s.Source = await probe.ConfigureAwait(false); s.Ready = DateTime.UtcNow; Version = s.Ready.Ticks; }
            catch (Exception e)
            {
                s.Probe = null;
                log.LogWarning(e, "Discover could not read {Title} for streaming", item.Title);
                throw new DiscoverException("Jellyfin can't read this video yet. Try again in a minute.");
            }
        }

        state.State = "ready";
        state.Percent = 1;
        var perSecond = s.Source.RunTimeTicks is > 0 ? s.File.Length / TimeSpan.FromTicks(s.Source.RunTimeTicks.Value).TotalSeconds : 0;
        state.Slow = s.File.BitField.PercentComplete < 100 && m.Monitor.DownloadRate < perSecond;
        return state;
    }

    private string Url(EngineFile f) => $"{host.GetApiUrlForLocalAccess(null, false).TrimEnd('/')}/DiscoverPlugin/Stream/{f.Token}/{f.Index}";

    /// <summary>Downloaded bytes in a row from the start of the file.</summary>
    private static long Contiguous(TorrentManager m, ITorrentManagerFile f)
    {
        var bits = f.BitField;
        var first = bits.FirstFalse();
        var pieces = first < 0 ? bits.Length : first;
        return Math.Min(f.Length, (long)pieces * m.Torrent!.PieceLength);
    }

    public IEnumerable<(EngineFile File, Tracked Item)> Playable()
    {
        var items = store.All();
        return _files.Values.Where(f => f.Source is not null).Select(f => (f, items.FirstOrDefault(t => t.Tag == f.Tag)!)).Where(x => x.Item2 is not null);
    }

    public EngineFile? ByToken(string token, int index) => _files.Values.FirstOrDefault(f => f.Index == index
        && CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(f.Token), System.Text.Encoding.UTF8.GetBytes(token)));

    /// <summary>Copies part of the file to the player. The engine's stream waits for missing pieces and fetches them first.</summary>
    public async Task Copy(EngineFile f, long from, long count, Stream to, CancellationToken ct)
    {
        var m = Manager(f.Tag) ?? throw new IOException("The stream was stopped.");
        _use.AddOrUpdate(f.Tag, (1, DateTime.UtcNow), (_, u) => (u.Readers + 1, DateTime.UtcNow));
        SemaphoreSlim? turn = null;
        try
        {
            var buffer = new byte[1 << 20];
            // The engine allows one open stream per torrent. Players and converters open the next before the last is quite closed, so wait for it.
            if (!f.File.BitField.AllTrue)
            {
                var mine = _turns.GetOrAdd(f.Tag, _ => new SemaphoreSlim(1, 1));
                if (!await mine.WaitAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false)) throw new IOException("This stream is already being read.");
                turn = mine;
            }

            // Finished files are read straight from the drive; that never competes with a live stream.
            await using var source = f.File.BitField.AllTrue && File.Exists(f.File.FullPath)
                ? new FileStream(f.File.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, true)
                : await (m.StreamProvider ?? throw new IOException("This torrent can't be streamed.")).CreateStreamAsync(f.File, false, ct).ConfigureAwait(false);
            source.Seek(from, SeekOrigin.Begin);
            while (count > 0)
            {
                var n = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(count, buffer.Length)), ct).ConfigureAwait(false);
                if (n <= 0) break;
                await to.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                count -= n;
                _use.AddOrUpdate(f.Tag, (1, DateTime.UtcNow), (_, u) => (u.Readers, DateTime.UtcNow));
            }
        }
        finally
        {
            turn?.Release();
            _use.AddOrUpdate(f.Tag, (0, DateTime.UtcNow), (_, u) => (Math.Max(0, u.Readers - 1), DateTime.UtcNow));
        }
    }

    /// <summary>What the Downloads list shows, in qBittorrent's words so the page treats both alike.</summary>
    public (string State, double Progress, long Size, long Speed, long Eta, int Seeds)? Status(string tag)
    {
        if (Manager(tag) is not { } m) return null;
        var size = m.HasMetadata && m.Files is { Count: > 0 } ? m.Files.Where(f => f.Priority != Priority.DoNotDownload).Sum(f => f.Length) : 0;
        var progress = m.PartialProgress / 100;
        var rate = m.Monitor.DownloadRate;
        var state = m.State switch
        {
            TorrentState.Metadata => "metaDL",
            TorrentState.Paused or TorrentState.Stopped => "stoppedDL",
            TorrentState.Hashing or TorrentState.HashingPaused or TorrentState.FetchingHashes => "checkingDL",
            TorrentState.Error => "error",
            TorrentState.Seeding => "uploading",
            _ => "downloading"
        };
        return (state, progress, size, rate, rate > 0 ? (long)((1 - progress) * size / rate) : 8640000, m.Peers.Seeds);
    }

    public async Task Act(string tag, string action)
    {
        var m = Manager(tag);
        switch (action)
        {
            case "pause": if (m is not null) await m.PauseAsync().ConfigureAwait(false); break;
            case "resume": if (m is not null) await m.StartAsync().ConfigureAwait(false); else await Start(tag).ConfigureAwait(false); break;
            case "remove": await Remove(tag, keepSource: false).ConfigureAwait(false); break;
            default: throw new DiscoverException("Unknown action.");
        }
    }

    /// <summary>Stops a stream. Downloaded files always stay on the drive.</summary>
    private async Task Remove(string tag, bool keepSource)
    {
        foreach (var f in _files.Values.Where(f => f.Tag == tag).ToList()) _files.TryRemove(f.Key, out _);
        Version = DateTime.UtcNow.Ticks;
        if (_managers.TryRemove(tag, out var m))
        {
            await m.StopAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            if (m.Engine is { } owner) await owner.RemoveAsync(m, RemoveMode.CacheDataOnly).ConfigureAwait(false);
        }

        if (keepSource) return;
        foreach (var ext in new[] { ".torrent", ".magnet" }) if (File.Exists(SourcePath(tag, ext))) File.Delete(SourcePath(tag, ext));
    }

    /// <summary>
    /// Finished streams nobody has watched for two minutes go to qBittorrent, which checks the files (quick: they are complete),
    /// seeds them, moves them to the download folder and lets Discover add them to the library as usual.
    /// </summary>
    public async Task HandOff(CancellationToken ct)
    {
        foreach (var (tag, m) in _managers.ToList())
        {
            if (!m.HasMetadata || m.PartialProgress < 100) continue;
            if (_use.TryGetValue(tag, out var u) && (u.Readers > 0 || DateTime.UtcNow - u.Last < TimeSpan.FromMinutes(2))) continue;
            var item = store.All().FirstOrDefault(t => t.Tag == tag);
            if (item is null) { await Remove(tag, false).ConfigureAwait(false); continue; }

            // A .torrent lets qBittorrent start at once; the engine keeps one for magnet links once it has the details.
            byte[]? file = File.Exists(SourcePath(tag, ".torrent")) ? await File.ReadAllBytesAsync(SourcePath(tag, ".torrent"), ct).ConfigureAwait(false)
                : m.MetadataPath is { Length: > 0 } meta && File.Exists(meta) ? await File.ReadAllBytesAsync(meta, ct).ConfigureAwait(false) : null;
            var magnet = file is null ? m.MagnetLink?.ToV1String() : null;
            // Skipped files must not be fetched by qBittorrent either.
            var skipped = m.Files.Select((f, i) => (f, i)).Where(x => x.f.Priority == Priority.DoNotDownload).Select(x => x.i).ToList();

            await m.StopAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            try { await qbit.Add(magnet, file, tag, hold: false, ct, downloadPath: QbitRoot).ConfigureAwait(false); }
            catch (DiscoverException e)
            {
                log.LogWarning("Discover could not hand {Title} to qBittorrent: {Reason}", item.Title, e.Message);
                await m.StartAsync().ConfigureAwait(false);
                continue;
            }

            if (skipped.Count > 0) _ = SkipLater(tag, skipped);
            await Remove(tag, keepSource: false).ConfigureAwait(false);
            store.Change(l => { if (l.FirstOrDefault(x => x.Tag == tag) is { } t) { t.Engine = null; t.StreamFile = null; } });
            log.LogInformation("Discover handed the finished stream of {Title} to qBittorrent", item.Title);
        }
    }

    /// <summary>qBittorrent only knows a torrent's files once it has added it, so skipped ones are set a moment later.</summary>
    private async Task SkipLater(string tag, List<int> files)
    {
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(3000).ConfigureAwait(false);
            try
            {
                var tor = (await qbit.List(CancellationToken.None).ConfigureAwait(false)).FirstOrDefault(t => t.Tags.Contains(tag));
                if (tor is null || tor.State.Contains("metaDL", StringComparison.OrdinalIgnoreCase)) continue;
                await qbit.Priority(tor.Hash, files, 0, CancellationToken.None).ConfigureAwait(false);
                return;
            }
            catch (DiscoverException) { }
        }
    }

    public void Dispose()
    {
        if (_engine is null) return;
        try { _engine.StopAllAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); } catch (Exception e) when (e is not OutOfMemoryException) { log.LogDebug(e, "Torrent engine stop"); }
        _engine.Dispose();
        _gate.Dispose();
    }
}
