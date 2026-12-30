using System.Collections.Concurrent;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.ForYou;

public record Card(string Kind, string TmdbId, string Name, int? Year, string? Overview, string? Poster, double Rating, string? LibraryId, string? Backdrop = null, string? Logo = null);

public record Row(string Id, string Name, List<Card> Items);

/// <summary>Turns what someone watched, favourited and owns into rows of suggestions.</summary>
public class Recommender(ILibraryManager library, IUserDataManager userData, HiddenTitles hidden, Tmdb tmdb)
{
    private const int RowLength = 20;

    // What each person saw at the start of their rows last time, so the next refresh leads with something else.
    private readonly ConcurrentDictionary<Guid, HashSet<string>> _lastSeen = new();

    private sealed record Seed(string Kind, string TmdbId, string Name, double Weight, bool Watched);

    private static string Key(string kind, string id) => kind + ":" + id;

    /// <summary>Random order in which a higher weight makes an early place more likely.</summary>
    private static List<T> Draw<T>(IEnumerable<T> items, Func<T, double> weight) =>
        items.Select(x => (Item: x, Place: Math.Log(1 - Random.Shared.NextDouble()) / Math.Max(weight(x), 1e-6))).OrderByDescending(x => x.Place).Select(x => x.Item).ToList();

    /// <param name="user">Whose taste and library access to use.</param>
    /// <param name="canGet">Whether this person may use Discover. Without it only titles already in the library are suggested.</param>
    /// <param name="ct">Cancels the lookups.</param>
    public async Task<(List<Card> Featured, List<Row> Rows, bool Offline)> For(User user, bool canGet, CancellationToken ct)
    {
        var owned = library.GetItemList(new InternalItemsQuery(user) { IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series], Recursive = true, IsVirtualItem = false })
            .Where(i => i.GetProviderId(MetadataProvider.Tmdb) is { Length: > 0 })
            .GroupBy(i => Key(i is Series ? "series" : "movie", i.GetProviderId(MetadataProvider.Tmdb)!)).ToDictionary(g => g.Key, g => g.First());
        var seeds = Seeds(user, owned);
        var lookups = seeds.Select(s => tmdb.Similar(s.Kind, s.TmdbId)).ToList();
        var trendingLookup = canGet ? tmdb.Trending() : Task.FromResult<List<Title>?>([]);
        await Task.WhenAll(lookups.Append(trendingLookup)).WaitAsync(ct).ConfigureAwait(false);
        var found = lookups.Select(l => l.Result).ToList();
        var trending = trendingLookup.Result;

        // A title suggested by several things you like, high on their lists, and well rated comes first.
        var scores = new Dictionary<string, (Title Title, double Score)>();
        for (var s = 0; s < seeds.Count; s++)
        {
            var list = found[s] ?? [];
            for (var i = 0; i < list.Count; i++)
            {
                var key = Key(list[i].Kind, list[i].TmdbId);
                var points = seeds[s].Weight * (1 - (i / 40.0)) * list[i].Quality;
                scores[key] = (list[i], (scores.TryGetValue(key, out var old) ? old.Score : 0) + points);
            }
        }

        var skip = hidden.Of(user.Id);
        var used = new HashSet<string>();
        var seen = _lastSeen.GetValueOrDefault(user.Id) ?? [];
        double Fresh(string kind, string id) => seen.Contains(Key(kind, id)) ? 0.03 : 1;
        // Squared, so strong suggestions still come up far more often than weak ones.
        var ranked = Draw(scores.Values, x => x.Score * x.Score * Fresh(x.Title.Kind, x.Title.TmdbId)).Select(x => x.Title).ToList();
        var rows = new List<Row>();
        void Add(string id, string name, IEnumerable<Title> titles, int atLeast)
        {
            var items = titles.Where(t => !owned.ContainsKey(Key(t.Kind, t.TmdbId)) && !skip.Contains(Key(t.Kind, t.TmdbId)) && !used.Contains(Key(t.Kind, t.TmdbId))).Take(RowLength).ToList();
            if (items.Count < atLeast) return;
            used.UnionWith(items.Select(t => Key(t.Kind, t.TmdbId)));
            rows.Add(new Row(id, name, items.Select(t => new Card(t.Kind, t.TmdbId, t.Name, t.Year, t.Overview, t.Poster, t.Rating, null, t.Backdrop)).ToList()));
        }

        if (canGet)
        {
            Add("foryou", "Recommended for you", ranked, 1);
            var shown = 0;
            for (var s = 0; s < seeds.Count && shown < 3; s++)
            {
                var before = rows.Count;
                Add("like-" + Key(seeds[s].Kind, seeds[s].TmdbId), (seeds[s].Watched ? "Because you watched " : "More like ") + seeds[s].Name, Draw(found[s] ?? [], t => t.Quality * Fresh(t.Kind, t.TmdbId)), 5);
                shown += rows.Count - before;
            }

            Add("trending", "Trending this week", Draw(trending ?? [], t => t.Quality * Fresh(t.Kind, t.TmdbId)), 1);
        }

        // Suggested and well rated titles come up more often.
        var ready = Draw(owned.Where(x => !skip.Contains(x.Key)), x => (1 + (scores.TryGetValue(x.Key, out var s) ? s.Score : 0) + ((x.Value.CommunityRating ?? 0) / 10)) * (seen.Contains(x.Key) ? 0.03 : 1))
            .Where(x => !Started(user, x.Value)).Take(RowLength)
            .Select(x => new Card(x.Value is Series ? "series" : "movie", x.Value.GetProviderId(MetadataProvider.Tmdb)!, x.Value.Name, x.Value.ProductionYear, null, null, Math.Round(x.Value.CommunityRating ?? 0, 1), x.Value.Id.ToString("N"))).ToList();
        if (ready.Count > 0) rows.Insert(Math.Min(1, rows.Count), new Row("library", "In your library, not watched yet", ready));

        _lastSeen[user.Id] = rows.SelectMany(r => r.Items.Take(8)).Select(c => Key(c.Kind, c.TmdbId)).ToHashSet();
        // The banner: suggestions and titles already here take turns. Library pictures are addresses on this server.
        var fresh = rows.Where(r => r.Id == "foryou").SelectMany(r => r.Items).Where(c => c.Backdrop is not null && c.Overview is not null).Take(3)
            .Select(async c => c with { Logo = await tmdb.Logo(c.Kind, c.TmdbId).ConfigureAwait(false) }).ToList();
        var own = ready.Select(c => (Card: c, Item: owned[Key(c.Kind, c.TmdbId)])).Where(x => x.Item.HasImage(ImageType.Backdrop, 0)).Take(canGet ? 2 : 5)
            .Select(x => x.Card with
            {
                Overview = x.Item.Overview, Backdrop = $"Items/{x.Card.LibraryId}/Images/Backdrop/0?maxWidth=1920&quality=80",
                Logo = x.Item.HasImage(ImageType.Logo, 0) ? $"Items/{x.Card.LibraryId}/Images/Logo?maxWidth=600&quality=90" : null
            }).ToList();
        var others = await Task.WhenAll(fresh).ConfigureAwait(false);
        var featured = Enumerable.Range(0, Math.Max(others.Length, own.Count)).SelectMany(i => new[] { others.ElementAtOrDefault(i), own.ElementAtOrDefault(i) }).OfType<Card>().ToList();
        return (featured, rows, trending is null || (found.Count > 0 && found.All(f => f is null)));
    }

    private bool Started(User user, BaseItem item) => item is Series
        ? library.GetItemList(new InternalItemsQuery(user) { AncestorIds = [item.Id], IncludeItemTypes = [BaseItemKind.Episode], IsPlayed = true, Recursive = true, Limit = 1 }).Count > 0
        : userData.GetUserData(user, item) is { } d && (d.Played || d.PlaybackPositionTicks > 0);

    /// <summary>What to base suggestions on: favourites and recent viewing first, then a random pick from the library.</summary>
    private List<Seed> Seeds(User user, Dictionary<string, BaseItem> owned)
    {
        var weights = new Dictionary<string, (double Weight, bool Watched)>();
        void Give(BaseItem? item, double weight, bool watched)
        {
            if (item?.GetProviderId(MetadataProvider.Tmdb) is not { Length: > 0 } id) return;
            var key = Key(item is Series ? "series" : "movie", id);
            if (!owned.ContainsKey(key)) return;
            var old = weights.GetValueOrDefault(key);
            weights[key] = (Math.Max(old.Weight, weight), old.Watched || watched);
        }

        foreach (var i in library.GetItemList(new InternalItemsQuery(user) { IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series], IsFavorite = true, Recursive = true, Limit = 30 })) Give(i, 3, false);
        foreach (var kind in new[] { BaseItemKind.Movie, BaseItemKind.Episode })
        {
            foreach (var i in library.GetItemList(new InternalItemsQuery(user) { IncludeItemTypes = [kind], Recursive = true, Limit = 60, OrderBy = [(ItemSortBy.DatePlayed, SortOrder.Descending)] }))
            {
                if (userData.GetUserData(user, i) is not { LastPlayedDate: { } at } d || (!d.Played && d.PlaybackPositionTicks <= 0)) continue;
                // Halves every three months, and something only begun counts for less.
                Give(i is Episode e ? e.Series : i, (d.Played ? 2.5 : 1.5) * Math.Pow(0.5, Math.Max(0, (DateTime.UtcNow - at).TotalDays) / 90), true);
            }
        }

        var picked = Draw(weights, x => x.Value.Weight).Take(12).Select(x => New(x.Key, x.Value.Weight, x.Value.Watched)).ToList();

        // New here, or little watched so far: fill up from the library, a different handful each time.
        foreach (var key in Draw(owned.Keys, _ => 1))
        {
            if (picked.Count >= 12) break;
            // One film of a series is enough, or eight Harry Potters would outvote everything else.
            if (weights.ContainsKey(key) || picked.Any(p => Start(p.Name) == Start(owned[key].Name))) continue;
            picked.Add(New(key, 0.5, false));
        }

        return picked;

        Seed New(string key, double weight, bool watched) => new(key[..key.IndexOf(':', StringComparison.Ordinal)], key[(key.IndexOf(':', StringComparison.Ordinal) + 1)..], owned[key].Name, weight, watched);
        static string Start(string name) => string.Join(' ', name.Split([' ', ':', '-'], StringSplitOptions.RemoveEmptyEntries).Take(2)).ToUpperInvariant();
    }
}
