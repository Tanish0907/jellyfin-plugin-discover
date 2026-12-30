using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using MediaBrowser.Controller.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ForYou;

public record Title(string Kind, string TmdbId, string Name, int? Year, string? Overview, string Poster, string? Backdrop, double Rating, double Quality);

/// <summary>Reads suggestion lists from TMDb and remembers them for a day.</summary>
public sealed class Tmdb(IServerConfigurationManager config, ILogger<Tmdb> log) : IDisposable
{
    // Jellyfin's own public TMDb key (from its open-source TMDb plugin), used unless one is set in that plugin's settings.
    private const string JellyfinKey = "4219e299c89411838049ab0dab19ebd5";

    // The second address answers on networks that block the first.
    private static readonly string[] Hosts = ["https://api.tmdb.org/3/", "https://api.themoviedb.org/3/"];

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private readonly ConcurrentDictionary<string, (DateTime Until, List<Title> List)> _cache = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<List<Title>?>>> _running = new();
    private readonly ConcurrentDictionary<string, string?> _logos = new();
    private readonly SemaphoreSlim _gate = new(6);

    public void Dispose() { _http.Dispose(); _gate.Dispose(); }

    public Task<List<Title>?> Similar(string kind, string id) => Soon($"{(kind == "series" ? "tv" : "movie")}/{Uri.EscapeDataString(id)}/recommendations", kind);

    public Task<List<Title>?> Trending() => Soon("trending/all/week", null);

    /// <summary>
    /// Waits a few seconds at most, so a slow connection doesn't hold up the home page.
    /// The lookup carries on after that, and its answer is there for the next refresh.
    /// </summary>
    private async Task<List<Title>?> Soon(string path, string? kind)
    {
        var lookup = _running.GetOrAdd(path, p => new Lazy<Task<List<Title>?>>(() => Run(p))).Value;
        if (await Task.WhenAny(lookup, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false) == lookup) return await lookup.ConfigureAwait(false);
        return _cache.TryGetValue(path, out var old) ? old.List : null;

        async Task<List<Title>?> Run(string p)
        {
            try { return await Get(p, kind).ConfigureAwait(false); }
            finally { _running.TryRemove(p, out _); }
        }
    }

    /// <summary>Null when TMDb can't be reached and nothing is remembered.</summary>
    private async Task<List<Title>?> Get(string path, string? kind)
    {
        var known = _cache.TryGetValue(path, out var c);
        if (known && c.Until > DateTime.UtcNow) return c.List;
        if (await Fetch(path, "language=" + Uri.EscapeDataString(Language())).ConfigureAwait(false) is not { } json) return known ? c.List : null;
        var list = Read(json, kind);
        foreach (var old in _cache.Where(x => x.Value.Until < DateTime.UtcNow.AddDays(-3)).Select(x => x.Key).ToList()) _cache.TryRemove(old, out _);
        _cache[path] = (DateTime.UtcNow.AddHours(24), list);
        return list;
    }

    /// <summary>The title drawn as a logo, or null when there is none or it takes too long.</summary>
    public async Task<string?> Logo(string kind, string id)
    {
        var path = $"{(kind == "series" ? "tv" : "movie")}/{Uri.EscapeDataString(id)}/images";
        if (_logos.TryGetValue(path, out var known)) return known;
        var lookup = Find();
        return await Task.WhenAny(lookup, Task.Delay(TimeSpan.FromSeconds(1.5))).ConfigureAwait(false) == lookup ? await lookup.ConfigureAwait(false) : null;

        async Task<string?> Find()
        {
            if (await Fetch(path, "include_image_language=en,null").ConfigureAwait(false) is not { } json) return null;
            using var doc = JsonDocument.Parse(json);
            var file = doc.RootElement.TryGetProperty("logos", out var logos)
                ? logos.EnumerateArray().Select(l => (Path: l.GetProperty("file_path").GetString(), Votes: l.TryGetProperty("vote_average", out var v) ? v.GetDouble() : 0))
                    .Where(l => l.Path?.EndsWith(".png", StringComparison.Ordinal) == true).OrderByDescending(l => l.Votes).Select(l => l.Path).FirstOrDefault()
                : null;
            if (_logos.Count > 2000) _logos.Clear();
            return _logos[path] = file is null ? null : "https://image.tmdb.org/t/p/w500" + file;
        }
    }

    /// <summary>The answer as valid JSON ("{}" for a title TMDb no longer has), or null when TMDb can't be reached.</summary>
    private async Task<string?> Fetch(string path, string query)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var host in Hosts)
            {
                try
                {
                    using var res = await _http.GetAsync($"{host}{path}?api_key={Uri.EscapeDataString(Key())}&{query}").ConfigureAwait(false);
                    if (res.StatusCode == System.Net.HttpStatusCode.NotFound) return "{}";
                    if (!res.IsSuccessStatusCode) { log.LogWarning("TMDb answered {Status} for {Path}", (int)res.StatusCode, path); continue; }
                    var json = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    using (JsonDocument.Parse(json)) return json;
                }
                catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException)
                {
                    // Not the exception itself: its text could hold the address with the key.
                    log.LogInformation("TMDb could not be read at {Host}: {Reason}", new Uri(host).Host, e.GetType().Name);
                }
            }

            return null;
        }
        finally { _gate.Release(); }
    }

    private static List<Title> Read(string json, string? kind)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<Title>();
        if (!doc.RootElement.TryGetProperty("results", out var results)) return list;
        foreach (var r in results.EnumerateArray())
        {
            string? S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
            double N(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
            var type = S("media_type") switch { "tv" => "series", "movie" => "movie", null => kind, _ => null };
            if (type is null || S("poster_path") is not { } poster || (S("title") ?? S("name")) is not { } name || !r.TryGetProperty("id", out var id)) continue;
            if (r.TryGetProperty("adult", out var adult) && adult.ValueKind == JsonValueKind.True) continue;
            // Nothing to watch yet, or too few votes to trust the rating.
            if (!DateTime.TryParse(S("release_date") ?? S("first_air_date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) || date > DateTime.UtcNow || N("vote_count") < 20 || N("vote_average") < 5.5) continue;
            // From about 0.1 to 1: well rated, and by many people.
            var quality = Math.Clamp((N("vote_average") - 5) / 3, 0.1, 1) * Math.Clamp(Math.Log10(N("vote_count")) / 4, 0.4, 1);
            list.Add(new Title(type, id.GetInt64().ToString(CultureInfo.InvariantCulture), name, date.Year, S("overview"), "https://image.tmdb.org/t/p/w342" + poster, S("backdrop_path") is { } b ? "https://image.tmdb.org/t/p/w1280" + b : null, Math.Round(N("vote_average"), 1), quality));
        }

        return list;
    }

    private string Language() => config.Configuration.PreferredMetadataLanguage is { Length: > 0 } l ? l : "en";

    private string Key()
    {
        var file = Path.Combine(config.ApplicationPaths.PluginConfigurationsPath, "Jellyfin.Plugin.Tmdb.xml");
        try { return File.Exists(file) && System.Xml.Linq.XDocument.Load(file).Root?.Element("TmdbApiKey")?.Value.Trim() is { Length: > 0 } k ? k : JellyfinKey; }
        catch (Exception e) when (e is System.Xml.XmlException or IOException) { return JellyfinKey; }
    }
}
