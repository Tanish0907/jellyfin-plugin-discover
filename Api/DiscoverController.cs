using System.ComponentModel.DataAnnotations;
using Jellyfin.Plugin.Discover.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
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
    [Required, RegularExpression(@"^\d{1,10}$")] public string TmdbId { get; set; } = string.Empty;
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
public class DiscoverController(IProviderManager providers, SearchJobs jobs, JackettClient jackett, QbitClient qbit, DownloadStore store, Importer importer, Streamer streamer, ILogger<DiscoverController> log) : ControllerBase
{
    private const string Tmdb = "TheMovieDb";
    private const string TmdbKey = "Tmdb";

    private ObjectResult Problem(DiscoverException e) => StatusCode(422, new { Message = e.Message });

    private static string? Image(string? url, string size) => url is not null && url.StartsWith("https://image.tmdb.org/t/p/", StringComparison.Ordinal) ? "https://image.tmdb.org/t/p/" + size + url[url.LastIndexOf('/')..] : null;

    [HttpGet("Titles")]
    public async Task<ActionResult> Titles([FromQuery, Required] string query, [FromQuery] string kind = "movie", CancellationToken ct = default)
    {
        try
        {
            var found = kind == "series"
                ? await providers.GetRemoteSearchResults<Series, SeriesInfo>(new RemoteSearchQuery<SeriesInfo> { SearchInfo = new SeriesInfo { Name = query, MetadataLanguage = "en" }, SearchProviderName = Tmdb, IncludeDisabledProviders = true }, ct).ConfigureAwait(false)
                : await providers.GetRemoteSearchResults<Movie, MovieInfo>(new RemoteSearchQuery<MovieInfo> { SearchInfo = new MovieInfo { Name = query, MetadataLanguage = "en" }, SearchProviderName = Tmdb, IncludeDisabledProviders = true }, ct).ConfigureAwait(false);
            return Ok(found.Select(r => (r, id: r.GetProviderId(TmdbKey))).Where(x => x.id is not null).Take(40).Select(x => new
            {
                Kind = kind, TmdbId = x.id, x.r.Name, Year = x.r.ProductionYear ?? x.r.PremiereDate?.Year, x.r.Overview, Poster = Image(x.r.ImageUrl, "w342"),
                LibraryId = importer.InLibrary(kind, x.id!)?.Id.ToString("N")
            }).ToList());
        }
        catch (HttpRequestException e)
        {
            log.LogWarning(e, "TheMovieDb search failed");
            return Problem(new DiscoverException("Can't reach TheMovieDb right now."));
        }
    }

    [HttpGet("Details")]
    public async Task<ActionResult> Details([FromQuery, Required] string tmdbId, [FromQuery] string kind = "movie", CancellationToken ct = default)
    {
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
            await qbit.Add(magnet, file, tag, a.Stream, ct).ConfigureAwait(false);
            store.Change(l => l.Add(new Tracked
            {
                Tag = tag, Kind = a.Kind == "series" ? "series" : "movie", Title = a.Title, Year = a.Year, TmdbId = a.TmdbId, Season = a.Season, Episode = a.Episode, Poster = Image(a.Poster, "w342"), Release = release.Title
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
            var torrents = await qbit.List(ct).ConfigureAwait(false);
            return Ok(store.All().OrderByDescending(t => t.Added).Select(t =>
            {
                var q = torrents.FirstOrDefault(x => x.Tags.Contains(t.Tag));
                return new { t.Tag, t.Kind, t.Title, t.Year, t.Season, t.Poster, t.Release, t.Added, t.Status, t.Message, State = q?.State, Progress = q?.Progress, Size = q?.Size, Speed = q?.Speed, Eta = q?.Eta, Seeds = q?.Seeds };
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
            Folders = new { Ok = Directory.Exists(c.LocalDownloadPath) && Directory.Exists(c.MoviesPath) && Directory.Exists(c.ShowsPath), Message = $"Downloads {Folder(c.LocalDownloadPath)}, movies {Folder(c.MoviesPath)}, shows {Folder(c.ShowsPath)}." }
        });
    }
}
