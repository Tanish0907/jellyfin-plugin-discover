using System.ComponentModel.DataAnnotations;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.ForYou;

public class HideRequest
{
    [Required, RegularExpression("^(movie|series)$")] public string Kind { get; set; } = string.Empty;
    [Required, RegularExpression("^[0-9]{1,12}$")] public string TmdbId { get; set; } = string.Empty;

    /// <summary>False brings the title back.</summary>
    public bool Hidden { get; set; } = true;
}

[ApiController]
[Authorize]
[Route("ForYou")]
public class ForYouController(IUserManager users, Recommender recommender, HiddenTitles hidden) : ControllerBase
{
    private Guid UserId => Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var id) ? id : Guid.Empty;

    [HttpGet("Rows")]
    public async Task<ActionResult> Rows(CancellationToken ct)
    {
        if (users.GetUserById(UserId) is not { } user) return Forbid();
        // Discover itself is for administrators only.
        var canGet = User.IsInRole("Administrator");
        var (featured, rows, offline) = await recommender.For(user, canGet, ct).ConfigureAwait(false);
        return Ok(new { CanDiscover = canGet, Offline = offline, Featured = featured, Rows = rows });
    }

    [HttpPost("Hide")]
    public ActionResult Hide([FromBody, Required] HideRequest r)
    {
        if (UserId == Guid.Empty) return Forbid();
        hidden.Set(UserId, r.Kind + ":" + r.TmdbId, r.Hidden);
        return NoContent();
    }

    /// <summary>The home page script. It holds nothing private, and loads before anyone signs in.</summary>
    [HttpGet("client.js")]
    [AllowAnonymous]
    [ResponseCache(Duration = 86400)]
    public ActionResult Client() => File(GetType().Assembly.GetManifestResourceStream("foryou.js")!, "text/javascript; charset=utf-8");
}
