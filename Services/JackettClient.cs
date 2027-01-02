using System.Net;
using System.Text.Json;
using System.Xml.Linq;

namespace Jellyfin.Plugin.Discover.Services;

/// <summary>An error whose message is safe and useful to show to the person.</summary>
public class DiscoverException(string message) : Exception(message);

public record Indexer(string Id, string Name, int[] Categories);

public sealed class JackettClient : IDisposable
{
    // Redirects are handled by hand: Jackett answers some downloads with a redirect to a magnet link.
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(150) };

    private static PluginConfiguration Config => Plugin.Instance!.Configuration;

    private (DateTime At, string Key, List<Indexer> List)? _indexers;

    /// <summary>Torznab categories: films 2000, TV 5000, audio 3000 (audiobooks 3030), books 7000 (e-books 7020, comics 7030).</summary>
    public static bool Carries(string kind, int cat) => kind switch
    {
        Kinds.Series => cat / 1000 == 5,
        Kinds.Music => cat / 1000 == 3 && cat != 3030,
        Kinds.Book => cat / 1000 == 7,
        _ => cat / 1000 == 2
    };

    private static string Categories(string kind) => kind switch
    {
        Kinds.Series => "5000", Kinds.Music => "3000", Kinds.Book => "7000", _ => "2000"
    };

    private static string Base => Config.JackettUrl.TrimEnd('/');

    private static string Key => Uri.EscapeDataString(Config.JackettApiKey);

    public void Dispose() => _http.Dispose();

    private async Task<string> Get(string path, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(Config.JackettApiKey)) throw new DiscoverException("Add your Jackett API key in Discover settings.");
        try
        {
            using var res = await _http.GetAsync(Base + path, ct).ConfigureAwait(false);
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden || (int)res.StatusCode is >= 300 and < 400) throw new DiscoverException("Jackett rejected the API key.");
            if (!res.IsSuccessStatusCode) throw new DiscoverException($"Jackett answered with error {(int)res.StatusCode}.");
            return await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or UriFormatException or InvalidOperationException)
        {
            throw new DiscoverException("Can't reach Jackett. Check its address in Discover settings.");
        }
    }

    /// <summary>Configured indexers that carry this kind of title, or all of them. The list is kept for ten minutes.</summary>
    public async Task<List<Indexer>> GetIndexers(string? kind, CancellationToken ct)
    {
        var key = Base + "\n" + Config.JackettApiKey;
        if (_indexers is not { } cached || cached.Key != key || DateTime.UtcNow - cached.At > TimeSpan.FromMinutes(10))
            _indexers = cached = (DateTime.UtcNow, key, await FetchIndexers(ct).ConfigureAwait(false));
        return kind is null ? cached.List : cached.List.Where(i => i.Categories.Any(c => Carries(kind, c))).ToList();
    }

    private async Task<List<Indexer>> FetchIndexers(CancellationToken ct)
    {
        var xml = await Get($"/api/v2.0/indexers/all/results/torznab/api?apikey={Key}&t=indexers&configured=true", ct).ConfigureAwait(false);
        XElement root;
        try { root = XElement.Parse(xml); }
        catch (System.Xml.XmlException) { throw new DiscoverException("Jackett sent an answer that couldn't be read."); }

        if (root.Name.LocalName == "error") throw new DiscoverException("Jackett: " + (string?)root.Attribute("description"));
        return root.Elements("indexer").Select(i => new Indexer((string?)i.Attribute("id") ?? string.Empty, (string?)i.Element("title") ?? string.Empty,
            i.Descendants("category").Concat(i.Descendants("subcat")).Select(c => (int?)c.Attribute("id") ?? 0).Distinct().ToArray())).Where(i => i.Id.Length > 0).ToList();
    }

    public async Task<List<Release>> Search(Indexer indexer, SearchRequest q, CancellationToken ct)
    {
        var kind = Kinds.Of(q.Kind);
        var json = await Get($"/api/v2.0/indexers/{Uri.EscapeDataString(indexer.Id)}/results?apikey={Key}&Query={Uri.EscapeDataString(q.ToQuery())}&Category%5B%5D={Categories(kind)}", ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var list = new List<Release>();
        if (!doc.RootElement.TryGetProperty("Results", out var results)) return list;
        foreach (var x in results.EnumerateArray())
        {
            var cats = x.TryGetProperty("Category", out var c) && c.ValueKind == JsonValueKind.Array ? c.EnumerateArray().Select(v => v.GetInt32()).ToList() : [];
            if (cats.Any(v => v / 1000 == 6) || (cats.Count > 0 && !cats.Any(v => Carries(kind, v)))) continue;
            var magnet = Str(x, "MagnetUri");
            var link = Str(x, "Link");
            if (link?.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) == true) { magnet ??= link; link = null; }
            var title = Str(x, "Title");
            if (title is null || (magnet is null && link is null)) continue;
            var r = new Release
            {
                Title = title, Trackers = [indexer.Name], Size = Num(x, "Size"), Seeders = (int)Num(x, "Seeders"), Peers = (int)Num(x, "Peers"),
                Published = DateTime.TryParse(Str(x, "PublishDate"), out var d) && d.Year > 1990 ? d.ToUniversalTime() : null, Link = link, Magnet = magnet
            };
            r.DedupKey = Str(x, "InfoHash")?.ToUpperInvariant() ?? $"{ReleaseParser.Normalize(title)}|{r.Size / 10_000_000}";
            ReleaseParser.Describe(r, q);
            if (kind == Kinds.Book && !ReleaseParser.IsBook(r, cats)) continue;
            list.Add(r);
        }

        return list;
    }

    /// <summary>Turns a release into either a magnet link or the bytes of a .torrent file.</summary>
    public async Task<(string? Magnet, byte[]? File)> Resolve(Release r, CancellationToken ct)
    {
        if (r.Magnet is not null) return (r.Magnet, null);
        // Jackett builds links from its own public address, so keep the path and always go through the configured one.
        if (!Uri.TryCreate(r.Link, UriKind.Absolute, out var u) || !u.AbsolutePath.Contains("/dl/", StringComparison.Ordinal)) throw new DiscoverException("This release has no usable download link.");
        try
        {
            using var res = await _http.GetAsync(Base + u.PathAndQuery, ct).ConfigureAwait(false);
            if ((int)res.StatusCode is >= 300 and < 400 && res.Headers.Location?.OriginalString is { } loc && loc.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)) return (loc, null);
            if (!res.IsSuccessStatusCode) throw new DiscoverException("The indexer didn't hand over this torrent. Try another release.");
            var bytes = await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length == 0 || bytes[0] != (byte)'d') throw new DiscoverException("The indexer sent something that isn't a torrent. Try another release.");
            return (null, bytes);
        }
        catch (HttpRequestException) { throw new DiscoverException("Can't reach Jackett to fetch this torrent."); }
    }

    private static string? Str(JsonElement x, string n) => x.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static long Num(JsonElement x, string n) => x.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? (long)v.GetDouble() : 0;
}

public class SearchJob
{
    private readonly Dictionary<string, Release> _byKey = [];
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public DateTime Started { get; } = DateTime.UtcNow;
    public int Total { get; set; }
    public int Finished { get; private set; }
    public List<string> Failed { get; } = [];
    public bool Done { get; set; }

    public void Add(List<Release> found)
    {
        lock (_byKey)
        {
            foreach (var r in found)
            {
                if (!_byKey.TryGetValue(r.DedupKey, out var old)) { _byKey[r.DedupKey] = r; continue; }
                old.Trackers = old.Trackers.Union(r.Trackers).ToList();
                old.Magnet ??= r.Magnet;
                if (r.Seeders > old.Seeders) { old.Seeders = r.Seeders; old.Peers = r.Peers; old.Score = r.Score; }
            }
        }
    }

    public void Finish(string? failed) { lock (_byKey) { Finished++; if (failed is not null) Failed.Add(failed); } }

    public Release? Find(string id) { lock (_byKey) return _byKey.Values.FirstOrDefault(r => r.Id == id); }

    public object Snapshot()
    {
        lock (_byKey)
            return new { Id, Total, Finished, Done, Failed = Failed.ToArray(), Results = _byKey.Values.OrderByDescending(r => r.Score).Take(400).ToArray() };
    }
}

public class SearchJobs(JackettClient jackett)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SearchJob> _jobs = new();

    public SearchJob? Get(string id) => _jobs.GetValueOrDefault(id);

    public async Task<SearchJob> Start(SearchRequest q, CancellationToken ct)
    {
        foreach (var old in _jobs.Values.Where(j => j.Started < DateTime.UtcNow.AddHours(-1)).ToList()) _jobs.TryRemove(old.Id, out _);
        q.Kind = Kinds.Of(q.Kind);
        var indexers = await jackett.GetIndexers(q.Kind, ct).ConfigureAwait(false);
        if (indexers.Count == 0) throw new DiscoverException("Jackett has no indexers for this kind of title.");
        var job = new SearchJob { Total = indexers.Count };
        _jobs[job.Id] = job;
        var timeout = TimeSpan.FromSeconds(Math.Clamp(Plugin.Instance!.Configuration.IndexerTimeoutSeconds, 5, 120));
        _ = Task.Run(async () =>
        {
            await Parallel.ForEachAsync(indexers, new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (ix, _) =>
            {
                string? failed = null;
                try
                {
                    using var cts = new CancellationTokenSource(timeout);
                    job.Add(await jackett.Search(ix, q, cts.Token).ConfigureAwait(false));
                }
                catch (Exception) { failed = ix.Name; }
                job.Finish(failed);
            }).ConfigureAwait(false);
            job.Done = true;
        }, CancellationToken.None);
        return job;
    }
}
