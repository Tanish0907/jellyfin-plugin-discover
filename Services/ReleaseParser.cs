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

    private static readonly (string Tag, Regex Rx)[] MusicRules =
    [
        ("FLAC", R(@"\bflac\b")), ("Hi-Res", R(@"\b(24\W?bit|hi\W?res|24-(44|48|88|96|192))\b")), ("ALAC", R(@"\balac\b")), ("MP3", R(@"\bmp3\b")),
        ("320 kbps", R(@"\b320\s?(k|kbps)?\b")), ("V0", R(@"\bv0\b")), ("AAC", R(@"\baac\b")), ("Opus", R(@"\bopus\b")), ("Discography", R(@"\b(discography|anthology|complete)\b")), ("Vinyl", R(@"\bvinyl\b"))
    ];

    private static readonly (string Tag, Regex Rx)[] BookRules =
    [
        ("EPUB", R(@"\bepubs?\b")), ("PDF", R(@"\bpdfs?\b")), ("MOBI", R(@"\bmobi\b")), ("AZW3", R(@"\b(azw3?|kfx)\b")), ("Comic", R(@"\b(cbz|cbr|cb7)\b")), ("FB2", R(@"\bfb2\b")), ("DjVu", R(@"\bdjvu?\b")),
        ("Collection", R(@"\b(collection|complete|saga|box\W?set|omnibus|(books?|volumes?|vols?\.?|tomes?)\s*0*1\s*(-|to|–)\s*\d+)\b|\bv?0{0,2}[01]\s*[-–~]\s*v?\d{2,4}\b|第0*1-\d+巻"))
    ];

    private static readonly Regex AudioWords = R(@"\b(audio\W?books?|audio|m4b|m4a|mp3|aac|flac|ogg|opus|\d{2,3}\s?kbps|unabridged|abridged|narrated|narrator|read by|dramati[sz]ed|graphic\W?audio|podcast)\b");
    private static readonly Regex NotBooks = R(@"\b(mkv|mp4|avi|x26[45]|h\W?26[45]|hevc|1080p|720p|2160p|blu-?ray|web-?(dl|rip)|hdtv|dvdrip|exe|apk|iso|repack|ost|soundtrack)\b");
    private static readonly Regex ComicWords = R(@"\b(manga|comics?|manhwa|manhua|webtoon|1r0n|danke(-empire)?|digital|ch(apter)?\.?\s?\d+|v(ol(ume)?)?\.?\s?\d{1,3})\b");
    private static readonly Regex Foreign = R(@"\b(spanish|espa[nñ]ol|castellano|french|fran[cç]ais|german|deutsch|italian[o]?|portuguese|russian|polish|dutch|turkish|catal[aà]n?|japanese|chinese|korean|raw|jp|jpn|ita|ger|fre|spa|rus)\b|[\u3040-\u30ff\u4e00-\u9fff\u0400-\u04ff]");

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
        if (q.Kind is Kinds.Music or Kinds.Book) { DescribeOther(r, q); return; }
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

    /// <summary>Music and books: no resolution or cinema recordings, and the title can sit anywhere in the release name.</summary>
    private static void DescribeOther(Release r, SearchRequest q)
    {
        var music = q.Kind == Kinds.Music;
        foreach (var (tag, rx) in music ? MusicRules : BookRules)
            if (rx.IsMatch(r.Title)) r.Tags.Add(tag);
        var n = " " + Normalize(r.Title) + " ";
        bool Has(string? s) => string.IsNullOrWhiteSpace(s) || Normalize(s).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 1 || char.IsDigit(w[0])).All(w => n.Contains(" " + w + " ", StringComparison.Ordinal));
        r.IsMatch = Has(q.Title) && Has(q.Artist);
        var format = music
            ? (r.Tags.Contains("FLAC") ? 12 : 0) + (r.Tags.Contains("Hi-Res") ? 3 : 0) + (r.Tags.Contains("320 kbps") || r.Tags.Contains("V0") ? 6 : 0) - (r.Tags.Contains("Discography") ? 10 : 0)
            : (r.Tags.Contains("EPUB") ? 16 : 0) + (r.Tags.Contains("Comic") ? 10 : 0) + (r.Tags.Contains("PDF") ? 5 : 0);
        if (!music && Foreign.IsMatch(StripTitle(r.Title, q.Title))) { r.Tags.Add("Other language"); format -= 25; }
        r.Score = (r.IsMatch ? 100 : 0) + Math.Min(Math.Log2(r.Seeders + 1), 9) * 5 + format - (r.Seeders == 0 ? 60 : 0);
    }

    /// <summary>
    /// Keeps only real book files. Most releases don't name their format, and some audiobooks don't say they are one,
    /// so the indexer's category and the size count too. What is inside is checked again once the download starts.
    /// </summary>
    public static bool IsBook(Release r, IReadOnlyCollection<int> categories)
    {
        string[] formats = ["EPUB", "PDF", "MOBI", "AZW3", "Comic", "FB2", "DjVu"];
        if (r.Tags.Any(formats.Contains)) return true;
        if (AudioWords.IsMatch(r.Title) || NotBooks.IsMatch(r.Title)) return false;
        var books = categories.Where(c => c / 1000 == 7).ToList();
        if (books.Count == 0) return false;
        if (books.Contains(7030) || (!books.Contains(7020) && ComicWords.IsMatch(r.Title))) { r.Tags.Insert(0, "Comic"); r.Score += 10; return true; }
        // A novel is a few megabytes. Hundreds of them mean sound or video.
        if (r.Size > (r.Tags.Contains("Collection") ? 600_000_000 : 60_000_000)) return false;
        r.Tags.Insert(0, "Ebook");
        return true;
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
    public string Kind { get; set; } = Kinds.Movie;
    public string Title { get; set; } = string.Empty;

    /// <summary>Artist for music, author for books. Optional.</summary>
    public string? Artist { get; set; }
    public int? Year { get; set; }
    public int? Season { get; set; }
    public int? Episode { get; set; }

    [System.Text.Json.Serialization.JsonIgnore] public bool IsSeries => Kind == Kinds.Series;

    public string ToQuery()
    {
        var t = ReleaseParser.Normalize(Title);
        if (Kind is Kinds.Music or Kinds.Book) return string.IsNullOrWhiteSpace(Artist) ? t : $"{ReleaseParser.Normalize(Artist)} {t}";
        if (!IsSeries) return Year is null ? t : $"{t} {Year}";
        if (Season is null) return t;
        return Episode is null ? $"{t} S{Season:00}" : $"{t} S{Season:00}E{Episode:00}";
    }
}
