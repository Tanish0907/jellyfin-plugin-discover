using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using SharpCompress.Archives;

namespace Jellyfin.Plugin.Books;

public record Chapter(string Href, int Words);

public record TocEntry(string Title, string Href, int Depth);

/// <summary>What the reader needs to know about a book before showing it.</summary>
public class BookInfo
{
    public string Kind { get; set; } = "other";
    public string? Title { get; set; }
    public string? Author { get; set; }
    public string? Language { get; set; }
    public bool Rtl { get; set; }
    public List<Chapter> Chapters { get; set; } = [];
    public List<TocEntry> Toc { get; set; } = [];

    /// <summary>The pictures of a comic, in reading order.</summary>
    public List<string> Pages { get; set; } = [];
    public string? Cover { get; set; }
}

/// <summary>Opens books on the server and hands out one piece at a time, so a 300 MB comic starts as quickly as a small one.</summary>
public sealed partial class BookFiles
{
    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".avif", ".bmp" };

    private sealed record Ticket(string Path, DateTime Until);

    private readonly ConcurrentDictionary<string, Ticket> _tickets = new();
    private readonly ConcurrentDictionary<string, (DateTime Changed, BookInfo Info, DateTime Used)> _known = new();

    public static string KindOf(string? path) => Path.GetExtension(path ?? string.Empty).ToLowerInvariant() switch
    {
        ".epub" => "epub", ".pdf" => "pdf", ".cbz" or ".cbr" or ".cb7" => "comic", _ => "other"
    };

    /// <summary>A random key that opens one book for a day. Pictures and style sheets inside a book can't send a sign-in, so it sits in the address.</summary>
    public string Issue(string path)
    {
        var now = DateTime.UtcNow;
        foreach (var old in _tickets.ToArray().Where(t => t.Value.Until < now)) _tickets.TryRemove(old.Key, out _);
        var key = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(20)).ToLowerInvariant();
        _tickets[key] = new(path, now.AddHours(24));
        return key;
    }

    public string? PathOf(string ticket) => _tickets.TryGetValue(ticket, out var t) && t.Until > DateTime.UtcNow ? t.Path : null;

    public BookInfo Info(string path)
    {
        var changed = File.GetLastWriteTimeUtc(path);
        if (_known.TryGetValue(path, out var k) && k.Changed == changed) { _known[path] = k with { Used = DateTime.UtcNow }; return k.Info; }
        var info = KindOf(path) switch { "epub" => Epub(path), "comic" => Comic(path), var other => new BookInfo { Kind = other } };
        _known[path] = (changed, info, DateTime.UtcNow);
        if (_known.Count > 24) foreach (var old in _known.ToArray().OrderBy(x => x.Value.Used).Take(8)) _known.TryRemove(old.Key, out _);
        return info;
    }

    // ---- EPUB ----

    private static ZipArchiveEntry? Find(ZipArchive zip, string name) =>
        zip.GetEntry(name) ?? zip.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), name, StringComparison.OrdinalIgnoreCase));

    private static string Text(ZipArchiveEntry e)
    {
        using var s = e.Open();
        using var r = new StreamReader(s, Encoding.UTF8, true);
        return r.ReadToEnd();
    }

    private static XDocument Xml(string text)
    {
        using var r = XmlReader.Create(new StringReader(Entities(text)), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, CheckCharacters = false });
        return XDocument.Load(r);
    }

    /// <summary>Named characters such as &amp;nbsp; are only known to HTML, so XML readers stop at them.</summary>
    private static string Entities(string text) => Named().Replace(text, m => m.Groups[1].Value is "amp" or "lt" or "gt" or "quot" or "apos" ? m.Value : WebUtility.HtmlDecode(m.Value) is var d && d != m.Value ? d : "&amp;" + m.Groups[1].Value + ";");

    /// <summary>Joins a link with the folder of the file it was found in.</summary>
    private static string Join(string from, string link)
    {
        var parts = (from.Contains('/', StringComparison.Ordinal) ? from[..from.LastIndexOf('/')] : string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var p in Uri.UnescapeDataString(link).Split('/'))
        {
            if (p is "" or ".") continue;
            if (p != "..") parts.Add(p);
            else if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
        }

        return string.Join('/', parts);
    }

    private static BookInfo Epub(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var box = Xml(Text(Find(zip, "META-INF/container.xml") ?? throw new InvalidDataException("This EPUB has no contents file.")));
        var opfName = box.Descendants().First(e => e.Name.LocalName == "rootfile").Attribute("full-path")!.Value;
        var opf = Xml(Text(Find(zip, opfName) ?? throw new InvalidDataException("This EPUB has no contents file.")));
        IEnumerable<XElement> All(string n) => opf.Descendants().Where(e => e.Name.LocalName == n);
        string? Meta(string n) => All(n).Select(e => WebUtility.HtmlDecode(e.Value).Trim()).FirstOrDefault(v => v.Length > 0);

        var items = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var i in All("manifest").Elements().Where(e => e.Attribute("id") is not null && e.Attribute("href") is not null)) items.TryAdd(i.Attribute("id")!.Value, i);
        string Full(XElement i) => Join(opfName, i.Attribute("href")!.Value);

        var spine = All("spine").FirstOrDefault();
        var info = new BookInfo
        {
            Kind = "epub", Title = Meta("title"), Language = Meta("language"),
            Author = string.Join(", ", All("creator").Select(e => Author(WebUtility.HtmlDecode(WebUtility.HtmlDecode(e.Value)))).Where(a => a.Length > 0).Distinct()),
            Rtl = (string?)spine?.Attribute("page-progression-direction") == "rtl"
        };
        foreach (var r in spine?.Elements().Where(e => e.Name.LocalName == "itemref") ?? [])
        {
            if (r.Attribute("idref") is not { } id || !items.TryGetValue(id.Value, out var item)) continue;
            var name = Full(item);
            if (Find(zip, name) is not { } entry) continue;
            info.Chapters.Add(new(name, Words(Text(entry))));
        }

        if (info.Chapters.Count == 0) throw new InvalidDataException("This EPUB has no readable chapters.");

        var cover = items.Values.FirstOrDefault(i => ((string?)i.Attribute("properties") ?? string.Empty).Split(' ').Contains("cover-image"))
            ?? (All("meta").FirstOrDefault(m => (string?)m.Attribute("name") == "cover")?.Attribute("content")?.Value is { } c && items.TryGetValue(c, out var ci) ? ci : null)
            ?? items.Values.FirstOrDefault(i => ((string?)i.Attribute("media-type") ?? string.Empty).StartsWith("image/", StringComparison.Ordinal) && i.Attribute("href")!.Value.Contains("cover", StringComparison.OrdinalIgnoreCase));
        if (cover is not null && Pictures.Contains(Path.GetExtension(Full(cover)))) info.Cover = Full(cover);

        try { Toc(zip, info, items, (string?)spine?.Attribute("toc"), Full); }
        catch (Exception e) when (e is XmlException or InvalidDataException or UriFormatException) { info.Toc.Clear(); }
        return info;
    }

    private static void Toc(ZipArchive zip, BookInfo info, Dictionary<string, XElement> items, string? ncxId, Func<XElement, string> full)
    {
        static string Clean(string s) => Spaces().Replace(WebUtility.HtmlDecode(s), " ").Trim();
        void Add(string title, string link, string from, int depth)
        {
            var at = link.IndexOf('#', StringComparison.Ordinal);
            var file = at == 0 ? from : Join(from, at < 0 ? link : link[..at]);
            if (title.Length > 0) info.Toc.Add(new(title, file + (at < 0 ? string.Empty : "#" + Uri.UnescapeDataString(link[(at + 1)..])), depth));
        }

        if (items.Values.FirstOrDefault(i => ((string?)i.Attribute("properties") ?? string.Empty).Split(' ').Contains("nav")) is { } nav && Find(zip, full(nav)) is { } navEntry)
        {
            var navs = Xml(Text(navEntry)).Descendants().Where(e => e.Name.LocalName == "nav").ToList();
            var toc = navs.FirstOrDefault(n => n.Attributes().Any(a => a.Name.LocalName == "type" && a.Value.Contains("toc", StringComparison.Ordinal))) ?? navs.FirstOrDefault();
            foreach (var a in toc?.Descendants().Where(e => e.Name.LocalName == "a" && e.Attribute("href") is not null) ?? [])
                Add(Clean(a.Value), a.Attribute("href")!.Value, full(nav), a.Ancestors().TakeWhile(x => x != toc).Count(x => x.Name.LocalName == "ol") - 1);
        }

        if (info.Toc.Count > 0) return;
        var ncx = ncxId is not null && items.TryGetValue(ncxId, out var n1) ? n1 : items.Values.FirstOrDefault(i => (string?)i.Attribute("media-type") == "application/x-dtbncx+xml");
        if (ncx is null || Find(zip, full(ncx)) is not { } ncxEntry) return;
        foreach (var p in Xml(Text(ncxEntry)).Descendants().Where(e => e.Name.LocalName == "navPoint"))
        {
            var label = p.Elements().FirstOrDefault(e => e.Name.LocalName == "navLabel")?.Value ?? string.Empty;
            if (p.Elements().FirstOrDefault(e => e.Name.LocalName == "content")?.Attribute("src")?.Value is { } src) Add(Clean(label), src, full(ncx), p.Ancestors().Count(a => a.Name.LocalName == "navPoint"));
        }
    }

    private static int Words(string html)
    {
        var body = html.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
        var text = Tags().Replace(body < 0 ? html : html[body..], " ");
        var n = 0;
        var inside = false;
        foreach (var c in text)
        {
            var space = char.IsWhiteSpace(c);
            if (!space && !inside) n++;
            inside = !space;
        }

        return n;
    }

    /// <summary>"Herbert, Frank" becomes "Frank Herbert", and notes such as "[Gulzar]" go.</summary>
    public static string Author(string name)
    {
        name = Spaces().Replace(Brackets().Replace(name.Replace('_', '.'), " "), " ").Trim();
        var parts = name.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 && !parts[0].Contains(' ', StringComparison.Ordinal) ? parts[1] + " " + parts[0] : name;
    }

    // ---- Comics ----

    /// <summary>Puts page 2 before page 10.</summary>
    public static string Natural(string s) => Digits().Replace(s.ToLowerInvariant(), m => m.Value.TrimStart('0').PadLeft(12, '0'));

    private static bool IsPage(string name) => Pictures.Contains(Path.GetExtension(name)) && !name.Contains("__MACOSX", StringComparison.Ordinal) && !Path.GetFileName(name).StartsWith('.');

    private static BookInfo Comic(string path)
    {
        var info = new BookInfo { Kind = "comic" };
        string? about = null;
        if (IsZip(path))
        {
            using var zip = ZipFile.OpenRead(path);
            info.Pages = zip.Entries.Select(e => e.FullName).Where(IsPage).OrderBy(Natural, StringComparer.Ordinal).ToList();
            if (zip.Entries.FirstOrDefault(e => e.Name.Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase)) is { } ci) about = Text(ci);
        }
        else
        {
            using var box = ArchiveFactory.OpenArchive(path);
            info.Pages = box.Entries.Where(e => !e.IsDirectory && e.Key is not null && IsPage(e.Key)).Select(e => e.Key!).OrderBy(Natural, StringComparer.Ordinal).ToList();
        }

        if (info.Pages.Count == 0) throw new InvalidDataException("This comic has no pages that can be shown.");
        info.Cover = info.Pages[0];
        try { if (about is not null) info.Rtl = Xml(about).Descendants("Manga").Any(m => m.Value == "YesAndRightToLeft"); }
        catch (XmlException) { }
        return info;
    }

    /// <summary>Plenty of .cbr files are really zip files, and the other way round, so go by the contents.</summary>
    private static bool IsZip(string path)
    {
        using var f = File.OpenRead(path);
        return f.ReadByte() == 'P' && f.ReadByte() == 'K';
    }

    // ---- Handing out pieces ----

    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".css"] = "text/css; charset=utf-8", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".png"] = "image/png", [".gif"] = "image/gif", [".webp"] = "image/webp", [".avif"] = "image/avif", [".bmp"] = "image/bmp",
        [".svg"] = "image/svg+xml", [".ttf"] = "font/ttf", [".otf"] = "font/otf", [".woff"] = "font/woff", [".woff2"] = "font/woff2", [".mp3"] = "audio/mpeg", [".m4a"] = "audio/mp4", [".mp4"] = "video/mp4"
    };

    /// <summary>One file from inside a book, or null when it isn't there or isn't something a book should show.</summary>
    public static (byte[] Data, string Type)? Piece(string path, string name)
    {
        var ext = Path.GetExtension(name);
        var page = ext.ToLowerInvariant() is ".xhtml" or ".html" or ".htm" or ".xml" or "";
        if (!page && !Types.ContainsKey(ext)) return null;
        if (!IsZip(path))
        {
            using var box = ArchiveFactory.OpenArchive(path);
            if (!Pictures.Contains(ext) || box.Entries.FirstOrDefault(e => e.Key == name) is not { } picture) return null;
            using var from = picture.OpenEntryStream();
            using var to = new MemoryStream();
            from.CopyTo(to);
            return (to.ToArray(), Types[ext]);
        }

        using var zip = ZipFile.OpenRead(path);
        if (Find(zip, name) is not { } entry) return null;
        if (page) return Page(Text(entry));
        using var source = entry.Open();
        using var copy = new MemoryStream((int)Math.Min(entry.Length, int.MaxValue));
        source.CopyTo(copy);
        return (copy.ToArray(), Types[ext]);
    }

    /// <summary>Browsers refuse to show a chapter with a single XML mistake, so those are sent as ordinary web pages instead.</summary>
    private static (byte[] Data, string Type) Page(string text)
    {
        // A chapter must not be able to send the reader to a website by itself.
        text = Refresh().Replace(text, "$1data-equiv");
        var fixedText = Entities(text);
        try
        {
            if (Xml(text).Root is { } root && root.Name == XName.Get("html", "http://www.w3.org/1999/xhtml")) return (Encoding.UTF8.GetBytes(Declaration().Replace(Doctype().Replace(fixedText, string.Empty, 1), string.Empty, 1)), "application/xhtml+xml; charset=utf-8");
        }
        catch (XmlException) { }

        // In a web page <a id="x"/> would stay open and swallow what follows.
        fixedText = SelfClosed().Replace(Declaration().Replace(fixedText, string.Empty, 1), "<$1$2></$1>");
        return (Encoding.UTF8.GetBytes(fixedText), "text/html; charset=utf-8");
    }

    [GeneratedRegex(@"&([A-Za-z][A-Za-z0-9]{1,30});")] private static partial Regex Named();
    [GeneratedRegex(@"<(style|script)\b.*?</\1>|<[^>]*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)] private static partial Regex Tags();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)")] private static partial Regex Brackets();
    [GeneratedRegex(@"\d+")] private static partial Regex Digits();
    [GeneratedRegex(@"^\s*<\?xml[^>]*\?>")] private static partial Regex Declaration();
    [GeneratedRegex(@"(<(?:[\w-]+:)?meta\b(?:[^>""']|""[^""]*""|'[^']*')*?)http-equiv", RegexOptions.IgnoreCase)] private static partial Regex Refresh();
    [GeneratedRegex(@"<!DOCTYPE[^>\[]*(\[[^\]]*\])?[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex Doctype();
    [GeneratedRegex(@"<(a|span|div|p|i|b|em|strong|title|script|style|h[1-6]|td|th|li|ul|ol|sup|sub|small|iframe|textarea)\b((?:[^>""']|""[^""]*""|'[^']*')*?)/>", RegexOptions.IgnoreCase)] private static partial Regex SelfClosed();
}
