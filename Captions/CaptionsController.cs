using System.ComponentModel.DataAnnotations;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Captions;

/// <summary>Used by the Captions window. Open to the people who may manage subtitles in Jellyfin.</summary>
[ApiController]
[Authorize(Policy = Policies.SubtitleManagement)]
[Route("Captions")]
public class CaptionsController(
    CaptionSource source, ILibraryManager library, ISubtitleManager subtitles, IProviderManager providers, IFileSystem files, ILogger<CaptionsController> log) : ControllerBase
{
    private const string Lang = "^[a-zA-Z]{3}$";

    private Guid UserId => Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var id) ? id : Guid.Empty;

    /// <summary>Only movies and episodes this person can see.</summary>
    private Video? Item(Guid id) => UserId != Guid.Empty && library.GetItemById<Video>(id, UserId) is { } v and (Movie or Episode) && v.IsFileProtocol ? v : null;

    [HttpGet("Search/{itemId:guid}")]
    public Task<ActionResult> Search(Guid itemId, [FromQuery, Required, RegularExpression(Lang)] string language, CancellationToken ct) => Answer(async () =>
    {
        if (Item(itemId) is not { } video) return NotFound();
        var found = await source.Search(video, language, ct).ConfigureAwait(false);
        return Ok(new { Has = Has(video, language), Results = found.Take(60) });
    });

    [HttpPost("Add/{itemId:guid}")]
    public Task<ActionResult> Add(Guid itemId, [FromQuery, Required, RegularExpression(Lang)] string language, [FromQuery, Required, RegularExpression(@"^\d{1,12}$")] string id, CancellationToken ct) => Answer(async () =>
    {
        if (Item(itemId) is not { } video) return NotFound();
        var pick = (await source.Search(video, language, ct).ConfigureAwait(false)).Find(c => c.Id == id);
        if (pick is null) return NotFound();
        await Save(video, pick, ct).ConfigureAwait(false);
        return Ok(new { Result = "added" });
    });

    /// <summary>Adds the best captions, unless there are some in this language already. Used for whole seasons.</summary>
    [HttpPost("Best/{itemId:guid}")]
    public Task<ActionResult> Best(Guid itemId, [FromQuery, Required, RegularExpression(Lang)] string language, CancellationToken ct) => Answer(async () =>
    {
        if (Item(itemId) is not { } video) return NotFound();
        if (Has(video, language)) return Ok(new { Result = "had" });
        var usable = (await source.Search(video, language, ct).ConfigureAwait(false)).Where(c => !c.Forced).Take(3);
        foreach (var c in usable)
        {
            try { await Save(video, c, ct).ConfigureAwait(false); return Ok(new { Result = "added" }); }
            catch (CaptionException e) { log.LogInformation("Skipped a caption for {Name}: {Reason}", video.Name, e.Message); }
        }

        return Ok(new { Result = "none" });
    });

    private async Task Save(Video video, Caption pick, CancellationToken ct)
    {
        var file = await source.Download(pick.Id, pick.Language, pick.Forced, pick.HearingImpaired, ct).ConfigureAwait(false);
        await using (file.Stream.ConfigureAwait(false)) await subtitles.UploadSubtitle(video, file).ConfigureAwait(false);
        providers.QueueRefresh(video.Id, new MetadataRefreshOptions(new DirectoryService(files)), RefreshPriority.High);
        log.LogInformation("Added {Language} captions to {Name}", pick.Language, video.Name);
    }

    private static bool Has(Video video, string language)
    {
        language = CaptionSource.Normalize(language);
        return video.GetMediaStreams().Any(s => s.Type == MediaStreamType.Subtitle && !s.IsForced && CaptionSource.Normalize(s.Language ?? string.Empty) == language);
    }

    private async Task<ActionResult> Answer(Func<Task<ActionResult>> work)
    {
        try { return await work().ConfigureAwait(false); }
        catch (CaptionException e) { return StatusCode(StatusCodes.Status502BadGateway, new { e.Message }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogError(e, "Captions could not be saved");
            return StatusCode(StatusCodes.Status500InternalServerError, new { Message = "The captions were found but couldn't be saved. Check that Jellyfin may write to this folder." });
        }
    }

    /// <summary>The page script. It holds nothing private, and loads before anyone signs in.</summary>
    [HttpGet("client.js")]
    [AllowAnonymous]
    [ResponseCache(Duration = 86400)]
    public ActionResult Client() => File(GetType().Assembly.GetManifestResourceStream("captions.js")!, "text/javascript; charset=utf-8");
}
