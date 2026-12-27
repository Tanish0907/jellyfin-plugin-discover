using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Discover.Services;

public class Release
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = string.Empty;
    public List<string> Trackers { get; set; } = [];
    public long Size { get; set; }
    public int Seeders { get; set; }
    public int Peers { get; set; }
    public DateTime? Published { get; set; }
    public string Resolution { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = [];
    public bool IsCam { get; set; }
    public bool IsMatch { get; set; }
    public double Score { get; set; }

    // Never sent to the browser: links carry the Jackett API key.
    [System.Text.Json.Serialization.JsonIgnore] public string? Link { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? Magnet { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string DedupKey { get; set; } = string.Empty;
}

public static partial class ReleaseParser
{
    private static readonly (string Tag, Regex Rx)[] TagRules =
    [
        ("REMUX", R(@"\bremux\b")), ("BluRay", R(@"\b(blu-?ray|bdrip|brrip)\b")), ("WEB-DL", R(@"\bweb-?dl\b")), ("WEBRip", R(@"\bweb-?rip\b")), ("HDTV", R(@"\bhdtv\b")),
        ("Dolby Vision", R(@"\b(dv|dovi|dolby\W?vision)\b")), ("HDR", R(@"\bhdr(10)?(\+|plus)?")),
        ("AV1", R(@"\bav1\b")), ("HEVC", R(@"\b(x265|h\W?265|hevc)\b")), ("H.264", R(@"\b(x264|h\W?264|avc)\b")),
        ("Atmos", R(@"\batmos\b")), ("5.1", R(@"(?<!\d)5\W1(?!\d)")), ("7.1", R(@"(?<!\d)7\W1(?!\d)")), ("Hindi", R(@"\bhindi\b")), ("Multi audio", R(@"\b(multi|dual\W?audio|dual)\b")), ("Subs", R(@"\b(e-?subs?|msubs?)\b"))
    ];

    private static readonly Regex Cam = R(@"\b(cam|camrip|hd-?cam|hdts|ts|telesync|hdtc|telecine|predvd|pre-?dvd|dvdscr|screener)\b");
    private static readonly Regex Year = new(@"(?<!\d)(19[2-9]\d|20[0-4]\d)(?!\d)", RegexOptions.Compiled);
    private static readonly Regex SeasonEp = R(@"\bs(\d{1,2})(?:\W?e(\d{1,3}))?");
    private static readonly Regex SeasonWord = R(@"\bseason\W?(\d{1,2})\b");
    private static readonly Regex EpFile = R(@"(?<![a-z0-9])(?:s(\d{1,2})\W?e(\d{1,3})|(\d{1,2})x(\d{2,3}))(?!\d)");

    private static Regex R(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string Normalize(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s.Replace("&", " and ", StringComparison.Ordinal).Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark || c is '\'' or '\u2019') continue;
            sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }

        return Regex.Replace(sb.ToString(), " +", " ").Trim();
    }

    public static string Resolution(string t)
    {
        if (Regex.IsMatch(t, @"\b(2160p|4k|uhd)\b", RegexOptions.IgnoreCase)) return "2160p";
        foreach (var r in new[] { "1080", "720", "576", "480" })
            if (Regex.IsMatch(t, $@"(?<!\d){r}[pi]\b", RegexOptions.IgnoreCase)) return r + "p";
        return string.Empty;
    }

    public static (int Season, int Episode)? EpisodeOf(string file)
    {
        var m = EpFile.Match(file);
        if (!m.Success) return null;
        var a = m.Groups[1].Success ? 1 : 3;
        return (int.Parse(m.Groups[a].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[a + 1].Value, CultureInfo.InvariantCulture));
    }

    public static void Describe(Release r, SearchRequest q)
    {
        r.Resolution = Resolution(r.Title);
        r.IsCam = Cam.IsMatch(StripTitle(r.Title, q.Title));
        foreach (var (tag, rx) in TagRules)
            if (rx.IsMatch(r.Title)) r.Tags.Add(tag);
        r.IsMatch = Matches(r.Title, q);
        r.Score = (r.IsMatch ? 100 : 0) - (r.IsCam ? 80 : 0)
            + Math.Min(Math.Log2(r.Seeders + 1), 9) * 5
            + r.Resolution switch { "2160p" => 18, "1080p" => 20, "720p" => 8, _ => 0 }
            - (r.Seeders == 0 ? 60 : 0);
    }

    private static string StripTitle(string release, string title)
    {
        var n = Normalize(release);
        var t = Normalize(title);
        var i = (" " + n + " ").IndexOf(" " + t + " ", StringComparison.Ordinal);
        return i < 0 ? n : n[Math.Min(i + t.Length, n.Length)..];
    }

    private static bool Matches(string release, SearchRequest q)
    {
        var n = " " + Normalize(release) + " ";
        var t = Normalize(q.Title);
        if (t.Length == 0) return true;
        var at = n.IndexOf(" " + t + " ", StringComparison.Ordinal);

        // Anything much before the title means it is a different title (or a site prefix, which is short).
        if (at < 0 || n[..at].Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 3) return false;
        var rest = n[(at + t.Length + 1)..];

        if (!q.IsSeries)
        {
            if (SeasonEp.IsMatch(rest)) return false;
            var y = Year.Match(rest);
            return !y.Success || q.Year is null || Math.Abs(int.Parse(y.Value, CultureInfo.InvariantCulture) - q.Year.Value) <= 1;
        }

        if (q.Season is null) return true;
        var m = SeasonEp.Match(rest);
        if (m.Success)
        {
            if (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) != q.Season) return false;
            return q.Episode is null || !m.Groups[2].Success || int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) == q.Episode;
        }

        var w = SeasonWord.Match(rest);
        return w.Success && int.Parse(w.Groups[1].Value, CultureInfo.InvariantCulture) == q.Season;
    }
}

public class SearchRequest
{
    public string Kind { get; set; } = "movie";
    public string Title { get; set; } = string.Empty;
    public int? Year { get; set; }
    public int? Season { get; set; }
    public int? Episode { get; set; }

    [System.Text.Json.Serialization.JsonIgnore] public bool IsSeries => Kind == "series";

    public string ToQuery()
    {
        var t = ReleaseParser.Normalize(Title);
        if (!IsSeries) return Year is null ? t : $"{t} {Year}";
        if (Season is null) return t;
        return Episode is null ? $"{t} S{Season:00}" : $"{t} S{Season:00}E{Episode:00}";
    }
}
