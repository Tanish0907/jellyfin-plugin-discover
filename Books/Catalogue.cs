using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Books;

/// <summary>A book or comic from a catalogue. Id is "ol:…" for Open Library and "al:…" for AniList.</summary>
public record Title(string Id, string Name, string? Author, int? Year, double Rating, string? Cover, string? Overview, bool Comic);

public record Found(Title Title, List<string> Subjects);

public record Series(string Name, bool Rtl, List<Title> Similar);

/// <summary>Looks books up at Open Library and comics at AniList. Both are free and need no account. Only titles, authors and genres are sent.</summary>
public sealed partial class Catalogue(IApplicationPaths paths, ILogger<Catalogue> log) : IDisposable
{
    private const string Fields = "key,title,author_name,first_publish_year,cover_i,ratings_average,ratings_count,editions,editions.title,editions.language,editions.cover_i";

    private readonly HttpClient _http = Client();
    private readonly SemaphoreSlim _books = new(4), _comics = new(2);
    private readonly ConcurrentDictionary<string, Lazy<Task<string?>>> _running = new();

    private static HttpClient Client()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("JellyfinBooksPlugin/1.0");
        return http;
    }

    public void Dispose() { _http.Dispose(); _books.Dispose(); _comics.Dispose(); }

    /// <summary>Answers are kept on disk. An old one is still used when the internet is down.</summary>
    private async Task<JsonDocument?> Ask(string name, TimeSpan keep, SemaphoreSlim turn, Func<HttpRequestMessage> make)
    {
        var file = Path.Combine(paths.CachePath, "books-plugin", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..32] + ".json");
        var text = File.Exists(file) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < keep ? await File.ReadAllTextAsync(file).ConfigureAwait(false) : null;
        // Several pages asking for the same thing share one lookup.
        text ??= await _running.GetOrAdd(name, _ => new(() => Fetch(file, turn, make))).Value.ConfigureAwait(false);
        _running.TryRemove(name, out _);
        if (text is null && File.Exists(file)) text = await File.ReadAllTextAsync(file).ConfigureAwait(false);
        try { return text is null ? null : JsonDocument.Parse(text); }
        catch (JsonException) { return null; }
    }

    private async Task<string?> Fetch(string file, SemaphoreSlim turn, Func<HttpRequestMessage> make)
    {
        await turn.WaitAsync().ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    using var ask = make();
                    using var res = await _http.SendAsync(ask).ConfigureAwait(false);
                    if (!res.IsSuccessStatusCode) { log.LogInformation("{Host} answered {Code}", ask.RequestUri?.Host, (int)res.StatusCode); return null; }
                    var text = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    using (JsonDocument.Parse(text)) { }
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    var tmp = file + "." + Guid.NewGuid().ToString("N")[..8];
                    await File.WriteAllTextAsync(tmp, text).ConfigureAwait(false);
                    File.Move(tmp, file, true);
                    return text;
                }
                catch (HttpRequestException) when (attempt == 0) { await Task.Delay(700).ConfigureAwait(false); }
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or IOException or UnauthorizedAccessException)
        {
            log.LogInformation("A book catalogue could not be read: {Reason}", e.Message);
            return null;
        }
        finally { turn.Release(); }
    }

    // ---- Open Library ----

    private Task<JsonDocument?> Library(string path, int days) => Ask(path, TimeSpan.FromDays(days), _books, () => new(HttpMethod.Get, "https://openlibrary.org" + path));

    private static string? Str(JsonElement x, string n) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static double Num(JsonElement x, string n) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    private static Title? Book(JsonElement x)
    {
        if (Str(x, "key") is not { } key || Str(x, "title") is not { } name) return null;
        var cover = (long)Num(x, "cover_i");
        // Books are listed under their original title. Use the English edition's, which is also what gets shared.
        if (x.TryGetProperty("editions", out var eds) && eds.ValueKind == JsonValueKind.Object && eds.TryGetProperty("docs", out var list) && list.GetArrayLength() > 0
            && list[0] is var ed && Str(ed, "title") is { } english && ed.TryGetProperty("language", out var ls) && ls.ValueKind == JsonValueKind.Array && ls.GetArrayLength() == 1 && ls[0].GetString() == "eng")
        {
            name = english;
            if (Num(ed, "cover_i") > 0) cover = (long)Num(ed, "cover_i");
        }

        name = Spaces().Replace(name, " ").Trim();
        var author = x.TryGetProperty("author_name", out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() > 0 ? a[0].GetString() : null;
        // A perfect score from three people says little, so few votes pull the rating towards the average.
        var votes = Num(x, "ratings_count");
        var rating = votes > 0 ? ((Num(x, "ratings_average") * votes) + (3.7 * 15)) / (votes + 15) : 0;
        return new("ol:" + key[(key.LastIndexOf('/') + 1)..], name, author?.Trim(' ', '.'), Num(x, "first_publish_year") is > 0 and var y ? (int)y : null, Math.Round(rating, 2), cover > 0 ? $"https://covers.openlibrary.org/b/id/{cover}-M.jpg" : null, null, false);
    }

    private static List<Title> Books(JsonDocument? d, string list)
    {
        using (d)
        {
            if (d is null || !d.RootElement.TryGetProperty(list, out var docs)) return [];
            return docs.EnumerateArray().Select(Book).Where(t => t?.Cover is not null && !IsJunk(t.Name)).Select(t => t!).DistinctBy(t => Key(t.Name)).ToList();
        }
    }

    private static string Query(string q, int limit, string? sort) => $"/search.json?lang=en&q={Uri.EscapeDataString(q)}&limit={limit}&fields={Fields}" + (sort is null ? string.Empty : "&sort=" + sort);

    public async Task<Found?> Find(string title, string author)
    {
        using var d = await Library($"/search.json?lang=en&title={Uri.EscapeDataString(Short(title))}&author={Uri.EscapeDataString(author)}&limit=1&fields={Fields},subject", 60).ConfigureAwait(false);
        if (d is null || !d.RootElement.TryGetProperty("docs", out var docs) || docs.GetArrayLength() == 0 || Book(docs[0]) is not { } t) return null;
        var subjects = docs[0].TryGetProperty("subject", out var s) && s.ValueKind == JsonValueKind.Array ? s.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList() : [];
        return new(t, subjects);
    }

    /// <summary>The books people read most that share all of these subjects.</summary>
    public async Task<List<Title>?> About(IReadOnlyList<string> subjects)
    {
        var d = await Library(Query(string.Join(" AND ", subjects.Select(s => $"subject:\"{s}\"")) + " AND language:eng", 70, "readinglog"), 5).ConfigureAwait(false);
        return d is null ? null : Books(d, "docs").Where(t => t.Rating >= 3.65).ToList();
    }

    public async Task<List<Title>?> By(string author)
    {
        var q = $"author:\"{author.Replace('"', ' ')}\"";
        // English editions, unless the author mostly writes in another language.
        foreach (var also in new[] { " AND language:eng", string.Empty })
        {
            var d = await Library(Query(q + also, 40, "readinglog"), 14).ConfigureAwait(false);
            if (d is null) return null;
            var list = Books(d, "docs").Where(t => t.Author is not null && Plain(t.Author) == Plain(author)).ToList();
            // Translators and editors turn up as authors too, but nobody rates their lists.
            if (list.Count >= 3 && list.Any(t => t.Rating > 0)) return list;
        }

        return [];
    }

    public async Task<List<Title>?> Popular()
    {
        var d = await Library($"/search.json?lang=en&q={Uri.EscapeDataString("trending_z_score:{0 TO *] AND language:eng AND readinglog_count:[200 TO *]")}&sort=trending&limit=60&fields={Fields}", 1).ConfigureAwait(false);
        return d is null ? null : Books(d, "docs");
    }

    public async Task<string?> Overview(string id)
    {
        if (!OpenId().IsMatch(id)) return null;
        using var d = await Library($"/works/{id[3..]}.json", 60).ConfigureAwait(false);
        if (d is null || !d.RootElement.TryGetProperty("description", out var x)) return null;
        var text = x.ValueKind == JsonValueKind.String ? x.GetString() : Str(x, "value");
        // Catalogue notes and links follow a line of dashes.
        return text is null ? null : Links().Replace(text.Split("----")[0], "$1").Trim();
    }

    // ---- AniList ----

    private const string Ask1 = "query($s:String){Page(perPage:1){media(search:$s,type:MANGA,sort:SEARCH_MATCH){title{romaji english}countryOfOrigin recommendations(sort:RATING_DESC,perPage:25){nodes{rating mediaRecommendation{id type isAdult format title{romaji english}averageScore description(asHtml:false)coverImage{large}startDate{year}staff(perPage:1){nodes{name{full}}}}}}}}}";

    public async Task<Series?> Comic(string name)
    {
        using var d = await Ask("anilist2:" + Plain(name), TimeSpan.FromDays(7), _comics, () => new(HttpMethod.Post, "https://graphql.anilist.co") { Content = JsonContent.Create(new { query = Ask1, variables = new { s = name } }) }).ConfigureAwait(false);
        if (d is null || !d.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("Page", out var page)) return null;
        var media = page.GetProperty("media");
        if (media.GetArrayLength() == 0) return new(name, false, []);
        var m = media[0];
        static string? Name(JsonElement t) => Str(t, "english") ?? Str(t, "romaji");
        var list = new List<Title>();
        foreach (var n in m.GetProperty("recommendations").GetProperty("nodes").EnumerateArray())
        {
            var r = n.GetProperty("mediaRecommendation");
            if (r.ValueKind != JsonValueKind.Object || Str(r, "type") != "MANGA" || Str(r, "format") == "NOVEL" || (r.TryGetProperty("isAdult", out var adult) && adult.ValueKind == JsonValueKind.True) || Num(n, "rating") < 1 || Name(r.GetProperty("title")) is not { } title) continue;
            var staff = r.GetProperty("staff").GetProperty("nodes");
            list.Add(new("al:" + (long)Num(r, "id"), title, staff.GetArrayLength() > 0 ? Str(staff[0].GetProperty("name"), "full") : null, Num(r.GetProperty("startDate"), "year") is > 0 and var y ? (int)y : null,
                Math.Round(Num(r, "averageScore") / 20, 2), Str(r.GetProperty("coverImage"), "large"), Str(r, "description") is { } about ? Html().Replace(about.Split("(Source")[0], " ").Trim() : null, true));
        }

        return new(Name(m.GetProperty("title")) ?? name, Str(m, "countryOfOrigin") == "JP", list);
    }

    // ---- Names ----

    /// <summary>"Dune: Deluxe Edition" and "Dune (1965)" are both looked up as "Dune".</summary>
    public static string Short(string title)
    {
        var t = Notes().Replace(title, " ").Trim();
        var at = t.IndexOfAny([':', ';']);
        return (at > 2 ? t[..at] : t).Trim();
    }

    public static bool IsJunk(string title) => Junk().IsMatch(title);

    /// <summary>For telling whether two titles are the same book.</summary>
    public static string Key(string title) => Plain(Article().Replace(Short(title), string.Empty));

    public static string Plain(string s)
    {
        var b = new StringBuilder();
        foreach (var c in s.Normalize(NormalizationForm.FormD)) if (char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.SpacingCombiningMark) b.Append(char.ToLowerInvariant(c));
        return b.ToString();
    }

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]")] private static partial Regex Notes();
    [GeneratedRegex(@"^(the|an?)\s+(?=\S)", RegexOptions.IgnoreCase)] private static partial Regex Article();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"<[^>]*>")] private static partial Regex Html();
    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")] private static partial Regex Links();
    [GeneratedRegex(@"^ol:OL[0-9]+W$")] public static partial Regex OpenId();
    [GeneratedRegex(@"\b(box(ed)? set|collection set|untitled|no, original|sparknotes|cliffsnotes|study guide|workbook|calendar|summary of)\b", RegexOptions.IgnoreCase)] private static partial Regex Junk();
}
