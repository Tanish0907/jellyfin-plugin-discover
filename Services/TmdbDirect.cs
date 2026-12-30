using System.Text.Json;

namespace Jellyfin.Plugin.Discover.Services;

public record TmdbHit(string Id, string Name, int? Year, string? Overview, string? Poster);

public record TmdbActor(string Name, string? Role, string? Photo);

public record TmdbDetails(string? Overview, string? Tagline, List<string> Genres, double? Rating, string? Certificate, int? Minutes, string? Backdrop, string? Logo, List<TmdbActor> Cast);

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

    public async Task<TmdbDetails> Details(string kind, string id, string? apiKey, CancellationToken ct)
    {
        var series = kind == Kinds.Series;
        var key = string.IsNullOrWhiteSpace(apiKey) ? JellyfinKey : apiKey.Trim();
        var extras = "credits,images," + (series ? "content_ratings" : "release_dates");
        using var res = await _http.GetAsync($"{(series ? "tv" : "movie")}/{Uri.EscapeDataString(id)}?api_key={Uri.EscapeDataString(key)}&language=en-US&include_image_language=en,null&append_to_response={extras}", ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) throw new DiscoverException($"TheMovieDb answered with error {(int)res.StatusCode}.");
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var r = doc.RootElement;

        static string? S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
        static double? N(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.GetDouble() is > 0 and var d ? d : null;
        static IEnumerable<JsonElement> L(JsonElement e, params string[] path)
        {
            foreach (var p in path) if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return [];
            return e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];
        }

        static string? Img(string? path, string size) => path is null ? null : $"https://image.tmdb.org/t/p/{size}{path}";

        var us = L(r, series ? "content_ratings" : "release_dates", "results").FirstOrDefault(x => S(x, "iso_3166_1") == "US");
        var certificate = us.ValueKind != JsonValueKind.Object ? null : series ? S(us, "rating") : L(us, "release_dates").Select(x => S(x, "certification")).FirstOrDefault(x => x is not null);
        var minutes = N(r, "runtime") ?? L(r, "episode_run_time").Where(x => x.ValueKind == JsonValueKind.Number).Select(x => (double?)x.GetDouble()).FirstOrDefault();
        var logo = L(r, "images", "logos").Where(x => S(x, "file_path")?.EndsWith(".svg", StringComparison.Ordinal) == false).OrderByDescending(x => N(x, "vote_average") ?? 0).Select(x => S(x, "file_path")).FirstOrDefault();
        return new TmdbDetails(S(r, "overview"), S(r, "tagline"), L(r, "genres").Select(g => S(g, "name")).OfType<string>().ToList(), N(r, "vote_average"), certificate, (int?)minutes,
            Img(S(r, "backdrop_path"), "w1280"), Img(logo, "w500"),
            L(r, "credits", "cast").Take(10).Select(c => new TmdbActor(S(c, "name") ?? "?", S(c, "character"), Img(S(c, "profile_path"), "w185"))).ToList());
    }
}
