using System.Text.Json;

namespace Jellyfin.Plugin.Discover.Services;

public record TmdbHit(string Id, string Name, int? Year, string? Overview, string? Poster);

/// <summary>
/// Searches TMDb directly at api.tmdb.org, TMDb's second address. Some networks reset connections to
/// api.themoviedb.org (the only address Jellyfin's own TMDb lookup uses), so this is the fallback when that comes back empty.
/// </summary>
public sealed class TmdbDirect : IDisposable
{
    // Jellyfin's own public TMDb key (from its open-source TMDb plugin), used unless one is set in the TMDb plugin's settings.
    private const string JellyfinKey = "4219e299c89411838049ab0dab19ebd5";
    private readonly HttpClient _http = new() { BaseAddress = new Uri("https://api.tmdb.org/3/"), Timeout = TimeSpan.FromSeconds(15) };

    public void Dispose() => _http.Dispose();

    public async Task<List<TmdbHit>> Search(string kind, string query, string? apiKey, CancellationToken ct)
    {
        var series = kind == Kinds.Series;
        var key = string.IsNullOrWhiteSpace(apiKey) ? JellyfinKey : apiKey.Trim();
        using var res = await _http.GetAsync($"search/{(series ? "tv" : "movie")}?api_key={Uri.EscapeDataString(key)}&language=en-US&include_adult=false&query={Uri.EscapeDataString(query)}", ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) throw new DiscoverException($"TheMovieDb answered with error {(int)res.StatusCode}.");
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var list = new List<TmdbHit>();
        foreach (var r in doc.RootElement.GetProperty("results").EnumerateArray())
        {
            string? S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
            var date = S(series ? "first_air_date" : "release_date");
            list.Add(new TmdbHit(r.GetProperty("id").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture), S(series ? "name" : "title") ?? "?",
                date is { Length: >= 4 } && int.TryParse(date[..4], out var y) ? y : null, S("overview"), S("poster_path") is { } p ? "https://image.tmdb.org/t/p/w342" + p : null));
        }

        return list;
    }
}
