using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Subtitles;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Captions;

/// <summary>An error whose message is safe and useful to show to the person.</summary>
public class CaptionException(string message) : Exception(message);

/// <param name="Exact">Made for this very file, so the timing fits.</param>
public record Caption(string Id, string Language, string Name, string Format, bool Exact, bool HearingImpaired, bool Forced, float? FrameRate, int Score);

/// <summary>Searches OpenSubtitles through the free service made for Stremio, which needs no account.</summary>
public partial class CaptionSource(IHttpClientFactory http, ILogger<CaptionSource> log)
{
    private const string SearchUrl = "https://opensubtitles-v3.strem.io/subtitles/";
    private const string FileUrl = "https://subs5.strem.io/en/download/subencoding-stremio-utf8/src-api/file/";
    private const string TitleUrl = "https://v3-cinemeta.strem.io/catalog/";
    private const int MaxBytes = 8 * 1024 * 1024;

    /// <summary>Jellyfin may use the older code of a language; the service uses the newer one.</summary>
    private static readonly Dictionary<string, string> Newer = new(StringComparer.OrdinalIgnoreCase)
    {
        ["alb"] = "sqi", ["arm"] = "hye", ["baq"] = "eus", ["bur"] = "mya", ["chi"] = "zho", ["cze"] = "ces", ["dut"] = "nld", ["fre"] = "fra",
        ["geo"] = "kat", ["ger"] = "deu", ["gre"] = "ell", ["ice"] = "isl", ["mac"] = "mkd", ["may"] = "msa", ["per"] = "fas", ["rum"] = "ron",
        ["slo"] = "slk", ["wel"] = "cym", ["scc"] = "srp", ["scr"] = "hrv", ["nob"] = "nor"
    };

    /// <summary>Codes only this service uses, and the language each belongs to.</summary>
    private static readonly Dictionary<string, string> Variants = new() { ["pob"] = "por", ["zht"] = "zho", ["zhe"] = "zho", ["spl"] = "spa" };

    private readonly ConcurrentDictionary<string, (DateTime Until, List<Caption> Found)> _recent = new();
    private readonly ConcurrentDictionary<string, string> _titles = new();

    public static string Normalize(string language) => Newer.GetValueOrDefault(language, language).ToLowerInvariant();

    /// <summary>Best first.</summary>
    public async Task<List<Caption>> Search(Video video, string language, CancellationToken ct)
    {
        language = Normalize(language);
        var all = await All(video, ct).ConfigureAwait(false);
        return [.. all.Where(c => c.Language == language).OrderByDescending(c => c.Score)];
    }

    private async Task<List<Caption>> All(Video video, CancellationToken ct)
    {
        var path = await AddressOf(video, ct).ConfigureAwait(false);
        if (path is null) return [];
        var print = Fingerprint(video.Path);
        if (print is { } p) path += $"/videoHash={p.Hash}&videoSize={p.Size}";
        if (_recent.TryGetValue(path, out var hit) && hit.Until > DateTime.UtcNow) return hit.Found;

        using var json = await Json(SearchUrl + path + ".json", ct).ConfigureAwait(false);
        var found = new List<Caption>();
        if (json.RootElement.TryGetProperty("subtitles", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            var file = Path.GetFileNameWithoutExtension(video.Path ?? string.Empty);
            foreach (var x in list.EnumerateArray())
                if (Read(x, file) is { } c) found.Add(c);
        }

        found = [.. found.DistinctBy(c => c.Id)];
        foreach (var old in _recent.Where(r => r.Value.Until < DateTime.UtcNow).ToList()) _recent.TryRemove(old.Key, out _);
        _recent[path] = (DateTime.UtcNow.AddMinutes(10), found);
        return found;
    }

    private static Caption? Read(JsonElement x, string file)
    {
        string Text(string name) => x.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : string.Empty;
        // The number in the address names the file. Only the number is kept, so an answer can never point the server elsewhere.
        var number = FileNumber().Match(Text("url"));
        var name = Text("subtitleFileName");
        var format = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
        if (format is not ("srt" or "ass" or "ssa" or "vtt")) { if (format is "sub" or "smi" or "idx" or "txt") return null; format = "srt"; }
        if (!number.Success) return null;
        var lang = Text("lang").ToLowerInvariant();
        var release = Text("movieReleaseName");
        var exact = Text("m") == "h";
        var forced = ForcedMark().IsMatch(name);
        var impaired = ImpairedMark().IsMatch(name);

        var score = Math.Max(Alike(file, name), Alike(file, release));
        if (exact) score += 100;
        if (Variants.TryGetValue(lang, out var main)) { lang = main; score -= 40; }
        if (forced) score -= 80;
        if (impaired) score -= 3;
        if (PartMark().IsMatch(name)) score -= 60; // half a movie, made for two discs
        float? fps = x.TryGetProperty("fpsMilli", out var f) && f.TryGetInt32(out var m) && m > 0 ? m / 1000f : null;
        return new Caption(number.Groups[1].Value, lang, name.Length > 0 ? name : release, format, exact, impaired, forced, fps, score);
    }

    /// <summary>How alike two release names are, 0 to 60. The kind of release matters most, as its timing differs.</summary>
    internal static int Alike(string file, string other)
    {
        var a = Words().Matches(file.ToLowerInvariant()).Select(m => m.Value).ToHashSet();
        var b = Words().Matches(other.ToLowerInvariant()).Select(m => m.Value).ToHashSet();
        if (a.Count == 0 || b.Count == 0) return 0;
        var score = 30 * a.Intersect(b).Count() / a.Count;
        var (ka, kb) = (Kind(file), Kind(other));
        if (kb == "cam" && ka != "cam") score -= 30; // filmed in a cinema, so the timing rarely fits
        else if (ka is not null && kb is not null) score += ka == kb ? 20 : -10;
        var group = Words().Matches(file.ToLowerInvariant()).LastOrDefault()?.Value;
        if (group is { Length: > 2 } && !group.All(char.IsDigit) && b.Contains(group)) score += 10;
        return score;
    }

    private static string? Kind(string name) =>
        CamMark().IsMatch(name) ? "cam" : DiscMark().IsMatch(name) ? "disc" : WebMark().IsMatch(name) ? "web" : TvMark().IsMatch(name) ? "tv" : null;

    public async Task<SubtitleResponse> Download(string id, string language, bool forced, bool impaired, CancellationToken ct)
    {
        if (!Number().IsMatch(id)) throw new CaptionException("That caption can't be found any more. Search again.");
        var bytes = await Fetch(FileUrl + id, ct).ConfigureAwait(false);
        var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        var format = text.StartsWith("WEBVTT", StringComparison.Ordinal) ? "vtt"
            : text.Contains("[Script Info]", StringComparison.OrdinalIgnoreCase) ? "ass"
            : SrtLine().IsMatch(text) ? "srt"
            : throw new CaptionException("This one isn't a usable captions file. Try another.");
        return new SubtitleResponse
        {
            Language = Normalize(language), Format = format, IsForced = forced, IsHearingImpaired = impaired,
            Stream = new MemoryStream(Encoding.UTF8.GetBytes(text))
        };
    }

    /// <summary>"movie/tt123" or "series/tt123:1:2". Null when the title can't be recognised.</summary>
    private async Task<string?> AddressOf(Video video, CancellationToken ct)
    {
        if (video is Episode e)
        {
            if (e.IndexNumber is not { } number || (e.ParentIndexNumber ?? e.Season?.IndexNumber) is not { } season) return null;
            var show = Imdb(e.Series) ?? await Find("series", e.SeriesName, e.Series?.ProductionYear, ct).ConfigureAwait(false);
            return show is null ? null : string.Create(CultureInfo.InvariantCulture, $"series/{show}:{season}:{number}");
        }

        var movie = Imdb(video) ?? await Find("movie", video.Name, video.ProductionYear, ct).ConfigureAwait(false);
        return movie is null ? null : "movie/" + movie;
    }

    private static string? Imdb(BaseItem? item) =>
        item is not null && item.ProviderIds.TryGetValue("Imdb", out var id) && ImdbId().IsMatch(id ?? string.Empty) ? id : null;

    /// <summary>Looks a title up by name, for items Jellyfin has no IMDb number for. The name must match, so a wrong film is never picked.</summary>
    private async Task<string?> Find(string kind, string? name, int? year, CancellationToken ct)
    {
        // Without details from the internet, Jellyfin names a title after its folder: "Coco (2017)".
        if (YearAtEnd().Match(name ?? string.Empty) is { Success: true } y4)
        {
            name = name![..y4.Index];
            year ??= int.Parse(y4.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        if (string.IsNullOrWhiteSpace(name)) return null;
        var key = $"{kind}|{name}|{year}";
        if (_titles.TryGetValue(key, out var known)) return known;
        using var json = await Json($"{TitleUrl}{kind}/top/search={Uri.EscapeDataString(name)}.json", ct).ConfigureAwait(false);
        if (!json.RootElement.TryGetProperty("metas", out var metas) || metas.ValueKind != JsonValueKind.Array) return null;
        static string Plain(string s) => string.Concat(s.ToLowerInvariant().Where(char.IsLetterOrDigit));
        foreach (var m in metas.EnumerateArray())
        {
            var id = m.TryGetProperty("id", out var i) ? i.GetString() : null;
            var title = m.TryGetProperty("name", out var n) ? n.GetString() : null;
            var info = m.TryGetProperty("releaseInfo", out var r) ? r.ToString() : string.Empty;
            if (id is null || title is null || !ImdbId().IsMatch(id) || Plain(title) != Plain(name)) continue;
            if (year is { } y && info.Length >= 4 && int.TryParse(info[..4], out var made) && Math.Abs(made - y) > 1) continue;
            return _titles[key] = id;
        }

        return null;
    }

    /// <summary>OpenSubtitles' own way to recognise a video file: its size plus its first and last 64 KB.</summary>
    internal (string Hash, long Size)? Fingerprint(string? path)
    {
        const int Block = 65536;
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            using var f = File.OpenRead(path);
            var size = f.Length;
            if (size < Block * 2) return null;
            var sum = (ulong)size;
            var part = new byte[Block];
            foreach (var at in new[] { 0, size - Block })
            {
                f.Position = at;
                f.ReadExactly(part);
                for (var i = 0; i < Block; i += 8) unchecked { sum += BitConverter.ToUInt64(part, i); }
            }

            return (sum.ToString("x16", CultureInfo.InvariantCulture), size);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private async Task<JsonDocument> Json(string url, CancellationToken ct)
    {
        try { return JsonDocument.Parse(await Fetch(url, ct).ConfigureAwait(false)); }
        catch (JsonException) { throw new CaptionException("The captions service sent an answer that couldn't be read. Try again later."); }
    }

    private async Task<byte[]> Fetch(string url, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                using var ask = new HttpRequestMessage(HttpMethod.Get, url);
                ask.Headers.UserAgent.ParseAdd("Jellyfin-Captions/1.0");
                using var res = await http.CreateClient().SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
                if (res.StatusCode == HttpStatusCode.TooManyRequests) throw new CaptionException("The captions service is asking for a break. Try again in a few minutes.");
                if (res.StatusCode == HttpStatusCode.NotFound) throw new CaptionException("The captions service doesn't have this any more. Try another.");
                if ((int)res.StatusCode >= 500 && attempt < 2) continue;
                if (!res.IsSuccessStatusCode) throw new CaptionException($"The captions service answered with error {(int)res.StatusCode}. Try again later.");
                using var into = new MemoryStream();
                await using var from = await res.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
                var part = new byte[81920];
                int n;
                while ((n = await from.ReadAsync(part, limit.Token).ConfigureAwait(false)) > 0)
                {
                    into.Write(part, 0, n);
                    if (into.Length > MaxBytes) throw new CaptionException("This file is too big to be captions. Try another.");
                }

                return into.ToArray();
            }
            catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                if (attempt < 2) continue;
                log.LogWarning("The captions service could not be reached: {Reason}", e.Message);
                throw new CaptionException("The captions service can't be reached. Check the internet connection and try again.");
            }
        }
    }

    [GeneratedRegex(@"/file/(\d{1,12})(?:$|[/?])")] private static partial Regex FileNumber();
    [GeneratedRegex(@"\s*[(\[]((?:19|20)\d{2})[)\]].*$")] private static partial Regex YearAtEnd();
    [GeneratedRegex(@"^\d{1,12}$")] private static partial Regex Number();
    [GeneratedRegex(@"^tt\d{5,10}$")] private static partial Regex ImdbId();
    [GeneratedRegex(@"[\p{L}\p{N}]+")] private static partial Regex Words();
    [GeneratedRegex(@"\d{1,2}:\d{2}[,.]\d{1,3}\s*-->\s*\d")] private static partial Regex SrtLine();
    [GeneratedRegex(@"[\W_](forced|foreign)([\W_]|$)", RegexOptions.IgnoreCase)] private static partial Regex ForcedMark();
    [GeneratedRegex(@"[\W_](hi|sdh|cc)([\W_]|$)", RegexOptions.IgnoreCase)] private static partial Regex ImpairedMark();
    [GeneratedRegex(@"[\W_](cd|disc)\W?[1-4]([\W_]|$)", RegexOptions.IgnoreCase)] private static partial Regex PartMark();
    [GeneratedRegex(@"\b(cam(rip)?|hdcam|telesync|hd-?ts|ts(rip)?|telecine|hd-?tc|dvd-?scr|screener)\b", RegexOptions.IgnoreCase)] private static partial Regex CamMark();
    [GeneratedRegex(@"blu-?ray|\bb[dr]-?rip|remux|\bdvd", RegexOptions.IgnoreCase)] private static partial Regex DiscMark();
    [GeneratedRegex(@"\bweb\b|web-?(dl|rip)|\b(amzn|nf|dsnp|hmax|atvp)\b", RegexOptions.IgnoreCase)] private static partial Regex WebMark();
    [GeneratedRegex(@"hdtv|\bpdtv", RegexOptions.IgnoreCase)] private static partial Regex TvMark();
}
