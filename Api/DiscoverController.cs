using System.ComponentModel.DataAnnotations;
using Jellyfin.Plugin.Discover.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Discover.Api;

public class AddRequest
{
    [Required] public string JobId { get; set; } = string.Empty;
    [Required] public string ReleaseId { get; set; } = string.Empty;
    [Required] public string Kind { get; set; } = "movie";
    [Required] public string Title { get; set; } = string.Empty;

    /// <summary>TMDb id for films and shows, MusicBrainz id for albums, empty for books.</summary>
    [RegularExpression(@"^[0-9A-Za-z-]{0,40}$")] public string? TmdbId { get; set; }
    public string? Artist { get; set; }
    public int? Year { get; set; }
    public int? Season { get; set; }
    public int? Episode { get; set; }

    /// <summary>True to watch it now rather than just download it.</summary>
    public bool Stream { get; set; }
    public string? Poster { get; set; }
}

/// <summary>Administrators only: these endpoints start downloads and write to the library.</summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("DiscoverPlugin")]
public class DiscoverController(IProviderManager providers, SearchJobs jobs, JackettClient jackett, QbitClient qbit, DownloadStore store, Importer importer, Streamer streamer, TorrentEngine engine, TmdbDirect tmdbDirect, IServerConfigurationManager serverConfig, ILogger<DiscoverController> log) : ControllerBase
{
    private const string Tmdb = "TheMovieDb";
    private const string TmdbKey = "Tmdb";

    private ObjectResult Problem(DiscoverException e) => StatusCode(422, new { Message = e.Message });

    private static string? Image(string? url, string size) => url is not null && url.StartsWith("https://image.tmdb.org/t/p/", StringComparison.Ordinal) ? "https://image.tmdb.org/t/p/" + size + url[url.LastIndexOf('/')..] : null;

    /// <summary>"Artist - Album" or "Author - Title" splits into its two parts.</summary>
    private static (string? Artist, string Title) Split(string query)
    {
        var i = query.IndexOf(" - ", StringComparison.Ordinal);
        return i > 0 ? (query[..i].Trim(), query[(i + 3)..].Trim()) : (null, query.Trim());
    }

    private async Task<ActionResult> Albums(string query, CancellationToken ct)
    {
        var (artist, title) = Split(query);
        var list = new List<object>();
        try
        {
            var info = new AlbumInfo { Name = title, MetadataLanguage = "en" };
            if (artist is not null) info.AlbumArtists = [artist];
            var found = await providers.GetRemoteSearchResults<MusicAlbum, AlbumInfo>(new RemoteSearchQuery<AlbumInfo> { SearchInfo = info, SearchProviderName = "MusicBrainz", IncludeDisabledProviders = true }, ct).ConfigureAwait(false);
            foreach (var r in found.Take(40))
            {
                var id = r.GetProviderId(MediaBrowser.Model.Entities.MetadataProvider.MusicBrainzReleaseGroup) ?? r.GetProviderId(MediaBrowser.Model.Entities.MetadataProvider.MusicBrainzAlbum) ?? string.Empty;
                var by = r.AlbumArtist?.Name ?? r.Artists?.FirstOrDefault()?.Name ?? artist;
                list.Add(new { Kind = Kinds.Music, TmdbId = id, r.Name, Artist = by, Year = r.ProductionYear ?? r.PremiereDate?.Year, r.Overview, Poster = r.ImageUrl, LibraryId = importer.InLibrary(Kinds.Music, id)?.Id.ToString("N") });
            }
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogInformation(e, "MusicBrainz search failed, searching releases directly"); }

        // MusicBrainz needs some searches spelt exactly. The torrent search works without it.
        list.Add(new { Kind = Kinds.Music, TmdbId = string.Empty, Name = title, Artist = artist, Year = (int?)null, Overview = (string?)null, Poster = (string?)null, LibraryId = (string?)null, Direct = true });
        return Ok(list);
    }

    [HttpGet("Titles")]
    public async Task<ActionResult> Titles([FromQuery, Required] string query, [FromQuery] string kind = "movie", CancellationToken ct = default)
    {
        kind = Kinds.Of(kind);
        if (kind == Kinds.Music) return await Albums(query, ct).ConfigureAwait(false);
        if (kind == Kinds.Book)
        {
            var (author, title) = Split(query);
            return Ok(new[] { new { Kind = Kinds.Book, TmdbId = string.Empty, Name = title, Artist = author, Year = (int?)null, Overview = (string?)null, Poster = (string?)null, LibraryId = (string?)null, Direct = true } });
        }

        try
        {
            var found = kind == "series"
                ? await providers.GetRemoteSearchResults<Series, SeriesInfo>(new RemoteSearchQuery<SeriesInfo> { SearchInfo = new SeriesInfo { Name = query, MetadataLanguage = "en" }, SearchProviderName = Tmdb, IncludeDisabledProviders = true }, ct).ConfigureAwait(false)
                : await providers.GetRemoteSearchResults<Movie, MovieInfo>(new RemoteSearchQuery<MovieInfo> { SearchInfo = new MovieInfo { Name = query, MetadataLanguage = "en" }, SearchProviderName = Tmdb, IncludeDisabledProviders = true }, ct).ConfigureAwait(false);
            var hits = found.Select(r => (r, id: r.GetProviderId(TmdbKey))).Where(x => x.id is not null)
                .Select(x => new TmdbHit(x.id!, x.r.Name ?? "?", x.r.ProductionYear ?? x.r.PremiereDate?.Year, x.r.Overview, Image(x.r.ImageUrl, "w342"))).ToList();
            // Jellyfin's lookup reports network failures as "nothing found", so an empty answer is checked again at api.tmdb.org.
            if (hits.Count == 0) hits = await tmdbDirect.Search(kind, query, TmdbApiKey(), ct).ConfigureAwait(false);
            return Ok(hits.Take(40).Select(h => new { Kind = kind, TmdbId = h.Id, h.Name, h.Year, h.Overview, h.Poster, LibraryId = importer.InLibrary(kind, h.Id)?.Id.ToString("N") }).ToList());
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning(e, "TheMovieDb search failed");
            return Problem(new DiscoverException("Can't reach TheMovieDb right now. This network may be blocking it."));
        }
        catch (DiscoverException e) { return Problem(e); }
    }

    /// <summary>The key set in Jellyfin's TMDb plugin, if any.</summary>
    private string? TmdbApiKey()
    {
        var file = Path.Combine(serverConfig.ApplicationPaths.PluginConfigurationsPath, "Jellyfin.Plugin.Tmdb.xml");
        if (!System.IO.File.Exists(file)) return null;
        try { return System.Xml.Linq.XDocument.Load(file).Root?.Element("TmdbApiKey")?.Value; }
        catch (System.Xml.XmlException) { return null; }
    }

    [HttpGet("Details")]
    public async Task<ActionResult> Details([FromQuery, Required] string tmdbId, [FromQuery] string kind = "movie", CancellationToken ct = default)
    {
        // Jellyfin's own lookup, further down, hangs for over a minute on networks that block its TMDb address.
        try { return Ok(await tmdbDirect.Details(Kinds.Of(kind), tmdbId, TmdbApiKey(), ct).ConfigureAwait(false)); }
        catch (Exception e) when (e is HttpRequestException or DiscoverException or System.Text.Json.JsonException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            log.LogInformation("Details for TMDb {Id} could not be read directly, trying Jellyfin's own lookup", tmdbId);
        }

        BaseItem probe = kind == "series" ? new Series { Name = "-" } : new Movie { Name = "-" };
        probe.SetProviderId(TmdbKey, tmdbId);
        BaseItem? full = null;
        List<PersonInfo>? people = null;
        string? backdrop = null, logo = null;
        try
        {
            if (kind == "series")
            {
                var p = providers.GetMetadataProviders<Series>(probe, new LibraryOptions()).OfType<IRemoteMetadataProvider<Series, SeriesInfo>>().FirstOrDefault(x => x.Name == Tmdb);
                var info = new SeriesInfo { MetadataLanguage = "en" };
                info.SetProviderId(TmdbKey, tmdbId);
                if (p is not null) { var r = await p.GetMetadata(info, ct).ConfigureAwait(false); full = r.Item; people = r.People?.ToList(); }
            }
            else
            {
                var p = providers.GetMetadataProviders<Movie>(probe, new LibraryOptions()).OfType<IRemoteMetadataProvider<Movie, MovieInfo>>().FirstOrDefault(x => x.Name == Tmdb);
                var info = new MovieInfo { MetadataLanguage = "en" };
                info.SetProviderId(TmdbKey, tmdbId);
                if (p is not null) { var r = await p.GetMetadata(info, ct).ConfigureAwait(false); full = r.Item; people = r.People?.ToList(); }
            }

            var images = (await providers.GetAvailableRemoteImages(probe, new RemoteImageQuery(Tmdb) { IncludeAllLanguages = false, IncludeDisabledProviders = true }, ct).ConfigureAwait(false)).ToList();
            backdrop = Image(images.Where(i => i.Type == ImageType.Backdrop).OrderBy(i => i.Language is null ? 0 : 1).ThenByDescending(i => i.CommunityRating ?? 0).FirstOrDefault()?.Url, "w1280");
            logo = Image(images.Where(i => i.Type == ImageType.Logo && (i.Language == "en" || i.Language is null) && !i.Url!.EndsWith(".svg", StringComparison.Ordinal)).OrderByDescending(i => i.CommunityRating ?? 0).FirstOrDefault()?.Url, "w500");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The page still works without the extras.
            log.LogWarning(e, "Could not load every detail for TMDb {Id}", tmdbId);
        }

        return Ok(new
        {
            full?.Overview, full?.Tagline, full?.Genres, Rating = full?.CommunityRating, Certificate = full?.OfficialRating,
            Minutes = full?.RunTimeTicks is { } t and > 0 ? (int?)TimeSpan.FromTicks(t).TotalMinutes : null, Backdrop = backdrop, Logo = logo,
            Cast = people?.Where(p => p.Type == Jellyfin.Data.Enums.PersonKind.Actor).Take(10).Select(p => new { p.Name, p.Role, Photo = Image(p.ImageUrl, "w185") }).ToList()
        });
    }

    [HttpPost("Search")]
    public async Task<ActionResult> Search([FromBody, Required] SearchRequest request, CancellationToken ct)
    {
        try { return Ok(new { (await jobs.Start(request, ct).ConfigureAwait(false)).Id }); }
        catch (DiscoverException e) { return Problem(e); }
    }

    [HttpGet("Search/{id}")]
    public ActionResult SearchState([FromRoute] string id) => jobs.Get(id) is { } j ? Ok(j.Snapshot()) : NotFound();

    [HttpPost("Add")]
    public async Task<ActionResult> Add([FromBody, Required] AddRequest a, CancellationToken ct)
    {
        try
        {
            var release = jobs.Get(a.JobId)?.Find(a.ReleaseId) ?? throw new DiscoverException("This search has expired. Search again.");
            var tag = "jf-" + Guid.NewGuid().ToString("N")[..12];
            var (magnet, file) = await jackett.Resolve(release, ct).ConfigureAwait(false);
            var kind = Kinds.Of(a.Kind);
            if (Kinds.IsVideo(kind) && string.IsNullOrEmpty(a.TmdbId)) throw new DiscoverException("This title has no TMDb id.");
            // Streams go to the built-in engine: it starts after a few megabytes and seeks instantly.
            var builtin = a.Stream && Kinds.IsVideo(kind) && Plugin.Instance!.Configuration.StreamEngine;
            if (builtin) await engine.Add(tag, magnet, file).ConfigureAwait(false);
            else await qbit.Add(magnet, file, tag, a.Stream && Kinds.IsVideo(kind), ct).ConfigureAwait(false);
            store.Change(l => l.Add(new Tracked
            {
                Engine = builtin ? TorrentEngine.Builtin : null,
                Tag = tag, Kind = kind, Title = a.Title, Artist = a.Artist, Year = a.Year, TmdbId = a.TmdbId ?? string.Empty, Season = a.Season, Episode = a.Episode,
                Poster = Kinds.IsVideo(kind) ? Image(a.Poster, "w342") : a.Poster is { } p && p.StartsWith("https://", StringComparison.Ordinal) ? p : null, Release = release.Title
            }));
            return Ok(new { Tag = tag });
        }
        catch (DiscoverException e) { return Problem(e); }
    }

    [HttpGet("Downloads")]
    public async Task<ActionResult> Downloads(CancellationToken ct)
    {
        try
        {
            var items = store.All();
            // Streams on the built-in engine don't need qBittorrent, so its absence shouldn't hide them.
            List<Torrent> torrents = [];
            try { torrents = await qbit.List(ct).ConfigureAwait(false); }
            catch (DiscoverException) when (items.All(t => t.Engine == TorrentEngine.Builtin || t.Status != "downloading")) { }
            return Ok(items.OrderByDescending(t => t.Added).Select(t =>
            {
                var q = torrents.FirstOrDefault(x => x.Tags.Contains(t.Tag));
                if (t.Engine == TorrentEngine.Builtin && engine.Status(t.Tag) is { } e)
                    q = new Torrent { State = e.State, Progress = e.Progress, Size = e.Size, Speed = e.Speed, Eta = e.Eta, Seeds = e.Seeds };
                return new { Builtin = t.Engine == TorrentEngine.Builtin, t.Tag, t.Kind, t.TmdbId, t.Title, t.Artist, t.Year, t.Season, t.Poster, t.Release, t.Added, t.Status, t.Message, t.Compress, t.CompressPercent, t.SavedBytes, State = q?.State, Progress = q?.Progress, Size = q?.Size, Speed = q?.Speed, Eta = q?.Eta, Seeds = q?.Seeds };
            }).ToList());
        }
        catch (DiscoverException e) { return Problem(e); }
    }

    [HttpPost("Downloads/{tag}/{what}")]
    public async Task<ActionResult> Act([FromRoute] string tag, [FromRoute] string what, CancellationToken ct)
    {
        try
        {
            if (what == "retry")
            {
                store.Change(l => { if (l.FirstOrDefault(x => x.Tag == tag) is { } s) { s.Status = "downloading"; s.Message = null; } });
                await importer.Run(ct).ConfigureAwait(false);
                return NoContent();
            }

            if (store.All().FirstOrDefault(x => x.Tag == tag)?.Engine == TorrentEngine.Builtin)
            {
                await engine.Act(tag, what).ConfigureAwait(false);
                if (what == "remove") store.Change(l => l.RemoveAll(x => x.Tag == tag));
                return NoContent();
            }

            var q = (await qbit.List(ct).ConfigureAwait(false)).FirstOrDefault(x => x.Tags.Contains(tag));
            if (q is not null) await qbit.Act(q.Hash, what, ct).ConfigureAwait(false);
            if (what == "remove") streamer.Forget(tag);
            if (what == "remove") store.Change(l => l.RemoveAll(x => x.Tag == tag));
            return NoContent();
        }
        catch (DiscoverException e) { return Problem(e); }
    }

    [HttpPost("Test")]
    public async Task<ActionResult> Test(CancellationToken ct)
    {
        async Task<object> Try(Func<Task<string>> f)
        {
            try { return new { Ok = true, Message = await f().ConfigureAwait(false) }; }
            catch (DiscoverException e) { return new { Ok = false, e.Message }; }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { return new { Ok = false, Message = "It took too long to answer." }; }
        }

        var c = Plugin.Instance!.Configuration;
        string Folder(string p) => Directory.Exists(p) ? "found" : "not found";
        return Ok(new
        {
            Jackett = await Try(async () => $"Connected. {(await jackett.GetIndexers(null, ct).ConfigureAwait(false)).Count} indexers.").ConfigureAwait(false),
            Qbit = await Try(async () => $"Connected. qBittorrent {await qbit.Version(ct).ConfigureAwait(false)}.").ConfigureAwait(false),
            Engine = new { Ok = true, Message = c.StreamEngine ? $"Streams use the built-in engine on port {c.StreamPort}{(engine.Running ? ", running" : ", starts with the first stream")}. Files go to {TorrentEngine.SaveRoot}." : "Off: streams go to qBittorrent." },
            Folders = new
            {
                Ok = new[] { c.LocalDownloadPath, c.MoviesPath, c.ShowsPath, c.MusicPath, c.BooksPath }.All(Directory.Exists) && (string.IsNullOrWhiteSpace(c.LocalIncompletePath) || Directory.Exists(c.LocalIncompletePath)),
                Message = $"Downloads {Folder(c.LocalDownloadPath)}, movies {Folder(c.MoviesPath)}, shows {Folder(c.ShowsPath)}, music {Folder(c.MusicPath)}, books {Folder(c.BooksPath)}"
                    + (string.IsNullOrWhiteSpace(c.LocalIncompletePath) ? "." : $", unfinished downloads {Folder(c.LocalIncompletePath)}.")
            }
        });
    }
}
