using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.Books;

public record Card(string Id, string Name, string? Author, int? Year, double Rating, string? Cover, string? Overview, bool Comic, string? LibraryId = null, double? Percent = null, string? Note = null);

public record Shelf(string Name, List<Card> Items);

/// <summary>A book file the person owns, with its name tidied up.</summary>
public record Owned(BaseItem Item, string Name, string? Author, string Folder, bool Comic, string? SeriesName);

/// <summary>Builds the rows on the Books page.</summary>
public partial class Shelves(ILibraryManager library, ReadingStore store, Catalogue catalogue)
{
    // Open Library's own subject names, from narrow to broad. Its books carry hundreds of stray labels, so only these are used.
    private static readonly string[] Genres =
    [
        "cyberpunk", "time travel", "dystopias", "space opera", "existentialism", "stoicism", "magic realism", "satire", "mythology", "epic poetry", "hindu mythology", "urdu poetry", "hindi poetry", "allegories", "guerrillas", "military history", "war stories",
        "travel writing", "autobiography", "memoirs", "true crime", "espionage", "detective and mystery stories", "horror tales", "epic fantasy", "fantasy fiction", "imaginary wars and battles", "political science", "political fiction", "totalitarianism", "imaginary places",
        "philosophy", "psychology", "self-help", "success", "happiness", "spirituality", "religion", "short stories", "poetry", "classic literature", "historical fiction", "thrillers", "romance", "adventure stories", "science fiction", "fantasy", "biography", "history", "science", "literary fiction"
    ];

    private readonly ConcurrentDictionary<Guid, HashSet<string>> _lastSeen = new();

    private static List<T> Draw<T>(IEnumerable<T> items, Func<T, double> weight) =>
        items.Select(x => (Item: x, Place: Math.Log(1 - Random.Shared.NextDouble()) / Math.Max(weight(x), 1e-6))).OrderByDescending(x => x.Place).Select(x => x.Item).ToList();

    public List<Owned> Of(User user)
    {
        var books = library.GetItemList(new InternalItemsQuery(user) { IncludeItemTypes = [BaseItemKind.Book], Recursive = true, IsVirtualItem = false }).Where(b => BookFiles.KindOf(b.Path) != "other").ToList();
        var folders = books.GroupBy(b => System.IO.Path.GetDirectoryName(b.Path)!).ToDictionary(g => g.Key, g => g.Count());
        var roots = library.GetVirtualFolders().SelectMany(f => f.Locations ?? []).Select(l => l.TrimEnd('/')).ToHashSet();
        return books.Select(b =>
        {
            var folder = System.IO.Path.GetDirectoryName(b.Path)!;
            var (name, author) = Tidy(b);
            var comic = BookFiles.KindOf(b.Path) == "comic";
            // Books lying loose in the library's main folder have nothing to do with each other.
            var series = !roots.Contains(folder) && (folders[folder] > 1 || comic) ? SeriesName(System.IO.Path.GetFileName(folder)) : null;
            // "Volume 16" alone says nothing.
            if (series is not null && VolumeOnly().IsMatch(name)) name = series + ", " + name;
            return new Owned(b, name, author, folder, comic, series);
        }).ToList();
    }

    /// <summary>File names such as "Title -- Author -- 2009 -- Publisher -- …" still say what the book is.</summary>
    private (string Name, string? Author) Tidy(BaseItem b)
    {
        var people = library.GetPeople(b).Where(p => p.Type == PersonKind.Author).Select(p => p.Name).ToList();
        var author = people.Count > 0 ? BookFiles.Author(people[0].Split(" and ", StringSplitOptions.None)[0].Split(" & ", StringSplitOptions.None)[0]) : null;
        var parts = b.Name.Split(" -- ", StringSplitOptions.TrimEntries);
        if (parts.Length > 2) { author ??= BookFiles.Author(parts[1].Split(';')[0]); return (parts[0].Trim('(', ' '), author); }
        return (b.Name, author);
    }

    public static string SeriesName(string folder) => Spaces().Replace(Notes().Replace(folder, " "), " ").Trim(' ', '-') is { Length: > 0 } s ? s : folder;

    private static List<Owned> Siblings(List<Owned> all, Owned one) =>
        one.SeriesName is null ? [] : all.Where(b => b.Folder == one.Folder).OrderBy(b => BookFiles.Natural(System.IO.Path.GetFileName(b.Item.Path)), StringComparer.Ordinal).DistinctBy(b => Catalogue.Plain(b.Name)).ToList();

    public Owned? Next(User user, Guid id)
    {
        var all = Of(user);
        if (all.FirstOrDefault(b => b.Item.Id == id) is not { } one) return null;
        var list = Siblings(all, one);
        var at = list.FindIndex(b => b.Item.Id == id);
        return at >= 0 && at + 1 < list.Count ? list[at + 1] : null;
    }

    private static Card Mine(Owned b, Reading? r = null, string? note = null) =>
        new("own:" + b.Item.Id.ToString("N"), b.Name, b.Author ?? b.SeriesName, b.Item.ProductionYear, 0, null, null, b.Comic, b.Item.Id.ToString("N"), r?.Percent, note);

    public async Task<(List<Card> Reading, List<Shelf> Rows, bool Offline)> For(User user, CancellationToken ct)
    {
        var all = Of(user);
        var byId = all.ToDictionary(b => b.Item.Id);
        var (read, hidden) = store.Read(user.Id, p => (p.Books.Where(x => byId.ContainsKey(x.Key)).ToDictionary(x => x.Key, x => x.Value), p.Hidden.ToHashSet()));

        // Books being read, and the next volume wherever one was finished.
        var reading = new List<(DateTime When, Card Card)>();
        foreach (var (id, r) in read)
        {
            if (!r.Finished && r.Percent > 0) { reading.Add((r.Updated, Mine(byId[id], r))); continue; }
            if (!r.Finished) continue;
            var list = Siblings(all, byId[id]);
            var at = list.FindIndex(b => b.Item.Id == id);
            if (at >= 0 && at + 1 < list.Count && !(read.TryGetValue(list[at + 1].Item.Id, out var n) && (n.Finished || n.Percent > 0))) reading.Add((r.Updated, Mine(list[at + 1], null, "Next in " + list[at + 1].SeriesName)));
        }

        var ownedNames = all.Select(b => Catalogue.Key(b.Name)).Concat(all.Where(b => b.SeriesName is not null).Select(b => Catalogue.Key(b.SeriesName!))).ToHashSet();
        bool Fresh(Title t) => !ownedNames.Contains(Catalogue.Key(t.Name)) && !hidden.Contains(t.Id);

        // Books you read count more than books you only own; recent ones most.
        double Weight(Owned b) => !read.TryGetValue(b.Item.Id, out var r) ? 1 : r.Percent < .03 && !r.Finished ? 1.5 : 3 + (5 / (1 + ((DateTime.UtcNow - r.Updated).TotalDays / 30)));
        var prose = all.Where(b => !b.Comic && b.Author is not null && !Catalogue.IsJunk(b.Name)).ToList();
        var seeds = Draw(prose.GroupBy(b => b.Author!), g => g.Max(Weight)).Take(5).Select(g => Draw(g, Weight)[0]).ToList();
        var comics = Draw(all.Where(b => b.Comic && b.SeriesName is not null).GroupBy(b => b.SeriesName!), g => g.Max(Weight)).Take(4).Select(g => g.Key).ToList();

        var popularJob = catalogue.Popular();
        var comicJobs = comics.Select(catalogue.Comic).ToList();
        var byJobs = seeds.Take(3).Select(s => catalogue.By(s.Author!)).ToList();
        var likeJobs = seeds.Select(Like).ToList();
        var work = Task.WhenAll([popularJob, .. comicJobs, .. byJobs, .. likeJobs]);
        // Slow answers are kept for the next visit instead of holding up this one.
        await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(7), ct)).ConfigureAwait(false);
        static T? Ready<T>(Task<T?> t) where T : class => t.IsCompletedSuccessfully ? t.Result : null;

        var seen = _lastSeen.GetValueOrDefault(user.Id) ?? [];
        var used = new HashSet<string>();
        List<Card> Pick(IEnumerable<Title> from, int most, bool inOrder = false)
        {
            var list = from.Where(Fresh).Where(t => !used.Contains(Catalogue.Key(t.Name))).ToList();
            var n = 0;
            var order = inOrder ? list : Draw(list, t => Math.Pow(Math.Max(t.Rating, 3), 3) * (seen.Contains(t.Id) ? .25 : 1) / (1 + (n++ / 25.0)));
            return order.Take(most).Where(t => used.Add(Catalogue.Key(t.Name))).Select(t => new Card(t.Id, t.Name, t.Author, t.Year, t.Rating, t.Cover, t.Overview, t.Comic)).ToList();
        }

        var likes = likeJobs.Select(Ready).ToList();
        var manga = comicJobs.Select(Ready).Where(c => c is not null).Select(c => c!).ToList();
        var rows = new List<Shelf>();
        void Add(string name, List<Card> items, int least = 4) { if (items.Count >= least) rows.Add(new(name, items)); }

        // One mixed row from everything, then a row for each reason.
        var mixed = Pick(likes.Where(l => l is not null).SelectMany(l => l!.List.Take(25)), 14);
        mixed.AddRange(Pick(manga.SelectMany(m => m.Similar.Take(8)), 6));
        Add("Picked for you", mixed.OrderBy(_ => Random.Shared.Next()).ToList());
        for (var i = 0; i < manga.Count && i < 2; i++) Add("More like " + comics[comicJobs.FindIndex(j => Ready(j) == manga[i])], Pick(manga[i].Similar, 20));
        foreach (var l in likes.Where(l => l is not null).Take(2)) Add($"Because you {(read.Any(r => r.Value.Percent > 0 && byId[r.Key].Name == l!.Name) ? "read" : "have")} {l!.Name}", Pick(l.List, 20));
        for (var i = 0; i < byJobs.Count; i++) if (Ready(byJobs[i]) is { } by) Add("More by " + seeds[i].Author, Pick(by, 20, true), 3);
        if (Ready(popularJob) is { } popular) Add("Popular this week", Pick(popular, 20));
        _lastSeen[user.Id] = rows.SelectMany(r => r.Items.Take(8)).Select(c => c.Id).ToHashSet();

        // Works without the internet too.
        var waiting = all.Where(b => !read.ContainsKey(b.Item.Id)).ToList();
        var firsts = waiting.GroupBy(b => b.SeriesName is null ? b.Item.Id.ToString() : b.Folder).Where(g => g.First().SeriesName is null || !read.Keys.Any(k => byId[k].Folder == g.Key)).Select(g => Siblings(all, g.First()).FirstOrDefault() ?? g.First());
        Add("On your shelf, not started", Draw(firsts, _ => 1).DistinctBy(b => Catalogue.Plain(b.Name)).Take(20).Select(b => Mine(b)).ToList(), 1);
        return (reading.OrderByDescending(x => x.When).Select(x => x.Card).DistinctBy(c => c.Id).Take(20).ToList(), rows, Ready(popularJob) is null && likes.All(l => l is null) && manga.Count == 0);
    }

    /// <summary>Well-read books that share this one's two narrowest genres, or one when two find too little.</summary>
    private async Task<Alike?> Like(Owned b)
    {
        if (await catalogue.Find(b.Name, b.Author!).ConfigureAwait(false) is not { } found) return null;
        var labels = found.Subjects.Select(s => s.ToLowerInvariant()).ToList();
        var genres = Genres.Where(g => labels.Any(l => l == g || l.StartsWith(g + ",", StringComparison.Ordinal) || l.EndsWith(", " + g, StringComparison.Ordinal) || l == "fiction, " + g)).ToList();
        if (genres.Count == 0) return null;
        var list = genres.Count > 1 ? await catalogue.About([genres[0], genres[^1]]).ConfigureAwait(false) ?? [] : [];
        if (list.Count < 12) list = [.. list, .. await catalogue.About([genres[0]]).ConfigureAwait(false) ?? []];
        var self = Catalogue.Plain(b.Author!);
        return new(b.Name, list.DistinctBy(t => t.Id).Where(t => t.Author is null || Catalogue.Plain(t.Author) != self).ToList());
    }

    private sealed record Alike(string Name, List<Title> List);

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]|\{[^}]*\}")] private static partial Regex Notes();
    [GeneratedRegex(@"^(vol(ume)?|chapter|book|part)?\.?\s*\d+$", RegexOptions.IgnoreCase)] private static partial Regex VolumeOnly();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
