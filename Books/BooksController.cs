using System.ComponentModel.DataAnnotations;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Books;

public class HideRequest
{
    [Required, RegularExpression("^(ol:OL[0-9]{1,12}W|al:[0-9]{1,12})$")] public string Id { get; set; } = string.Empty;
    public bool Hidden { get; set; } = true;
}

[ApiController]
[Authorize]
[Route("BooksPlugin")]
public class BooksController(ILibraryManager library, IUserManager users, IUserDataManager userData, IServerConfigurationManager config, BookFiles files, ReadingStore store, Shelves shelves, Catalogue catalogue, ILogger<BooksController> log) : ControllerBase
{
    private User? Me => Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var id) ? users.GetUserById(id) : null;

    /// <summary>The book, if this person is allowed to see it.</summary>
    private BaseItem? Mine(User user, Guid id) =>
        library.GetItemList(new InternalItemsQuery(user) { ItemIds = [id], IncludeItemTypes = [BaseItemKind.Book], Recursive = true }).FirstOrDefault(b => System.IO.File.Exists(b.Path));

    private ObjectResult Problem(string message) => StatusCode(422, new { Message = message });

    [HttpGet("Shelves")]
    public async Task<ActionResult> Rows(CancellationToken ct)
    {
        if (Me is not { } user) return Forbid();
        var (reading, rows, offline) = await shelves.For(user, ct).ConfigureAwait(false);
        // Only administrators can use Discover, which does the downloading.
        return Ok(new { CanGet = User.IsInRole("Administrator"), Offline = offline, Reading = reading, Rows = rows });
    }

    [HttpGet("Overview")]
    public async Task<ActionResult> Overview([FromQuery, Required] string id) => Ok(new { Text = await catalogue.Overview(id).ConfigureAwait(false) });

    [HttpPost("Hide")]
    public ActionResult Hide([FromBody, Required] HideRequest r)
    {
        if (Me is not { } user) return Forbid();
        store.Change(user.Id, p => { if (r.Hidden) p.Hidden.Add(r.Id); else p.Hidden.Remove(r.Id); });
        return NoContent();
    }

    /// <summary>Everything the reader needs to open a book, including where this person stopped.</summary>
    [HttpGet("Open/{id:guid}")]
    public async Task<ActionResult> Open([FromRoute] Guid id, CancellationToken ct)
    {
        if (Me is not { } user) return Forbid();
        if (Mine(user, id) is not { } book) return NotFound();
        BookInfo info;
        try { info = files.Info(book.Path); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "Could not open the book {Path}", book.Path);
            return Problem("This file is damaged or isn't a real book file, so it can't be opened.");
        }

        var me = shelves.Of(user).FirstOrDefault(b => b.Item.Id == id);
        var rtl = info.Rtl;
        if (info.Kind == "comic" && !rtl && me?.SeriesName is { } series)
        {
            // Japanese comics read from right to left. Don't wait long for the answer: the reader has a switch for it.
            try { rtl = (await catalogue.Comic(series).WaitAsync(TimeSpan.FromSeconds(2.5), ct).ConfigureAwait(false))?.Rtl == true; }
            catch (TimeoutException) { }
        }

        var state = store.Read(user.Id, p => p.Books.GetValueOrDefault(id));
        if (state is null && userData.GetUserData(user, book) is { PlaybackPositionTicks: > 0 } old)
        {
            // Carry on from Jellyfin's own reader.
            state = info.Kind == "epub" ? new() { Chapter = -1, Percent = Math.Clamp(old.PlaybackPositionTicks / 1e7, 0, 1) } : new() { Chapter = (int)(old.PlaybackPositionTicks / 1e4) };
        }

        var next = shelves.Next(user, id);
        return Ok(new
        {
            Ticket = files.Issue(book.Path), info.Kind, Title = me?.Name ?? book.Name, Author = me?.Author ?? (string.IsNullOrEmpty(info.Author) ? null : info.Author), Series = me?.SeriesName, info.Language, Rtl = rtl, info.Chapters, info.Toc, info.Pages,
            State = state ?? new Reading(), Next = next is null ? null : new { Id = next.Item.Id.ToString("N"), next.Name }
        });
    }

    [HttpPost("State/{id:guid}")]
    public ActionResult Save([FromRoute] Guid id, [FromBody, Required] Reading r)
    {
        if (Me is not { } user) return Forbid();
        if (Mine(user, id) is not { } book) return NotFound();
        if (r.Marks.Count > 5000) return BadRequest();
        r.Percent = Math.Clamp(double.IsFinite(r.Percent) ? r.Percent : 0, 0, 1);
        r.Updated = DateTime.UtcNow;
        var was = false;
        store.Change(user.Id, p => { was = p.Books.GetValueOrDefault(id)?.Finished == true; p.Books[id] = r; });

        // Keep Jellyfin's own "continue reading" and "played" marks right too.
        var d = userData.GetUserData(user, book);
        if (d is not null)
        {
            d.PlaybackPositionTicks = r.Finished ? 0 : BookFiles.KindOf(book.Path) == "epub" ? (long)(r.Percent * 1e7) : r.Chapter * 10000L;
            d.LastPlayedDate = r.Updated;
            if (r.Finished && !was) { d.Played = true; d.PlayCount++; }
            userData.SaveUserData(user, book, d, UserDataSaveReason.PlaybackProgress, CancellationToken.None);
        }

        return NoContent();
    }

    /// <summary>A chapter, picture or style sheet from inside a book. The ticket stands in for a sign-in.</summary>
    [HttpGet("File/{ticket}/{**name}")]
    [AllowAnonymous]
    public ActionResult Piece([FromRoute] string ticket, [FromRoute] string name)
    {
        if (files.PathOf(ticket) is not { } path) return NotFound();
        // Books may hold scripts and links to outside trackers. Neither is allowed to run or load.
        Response.Headers.ContentSecurityPolicy = "default-src 'self' data: blob:; script-src 'none'; connect-src 'none'; object-src 'none'; form-action 'none'; base-uri 'none'; frame-ancestors 'self'; style-src 'self' 'unsafe-inline' data:";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Response.Headers.CacheControl = "private, max-age=43200";
        if (BookFiles.KindOf(path) == "pdf") return PhysicalFile(path, "application/pdf", true);
        try { return BookFiles.Piece(path, name) is { } p ? File(p.Data, p.Type) : NotFound(); }
        catch (Exception e) when (e is IOException or InvalidDataException or SharpCompress.Common.SharpCompressException) { log.LogWarning(e, "Could not read {Name} from {Path}", name, path); return NotFound(); }
    }

    /// <summary>The first page or cover, for books Jellyfin has no picture of. Like Jellyfin's own pictures, this needs no sign-in.</summary>
    [HttpGet("Cover/{id:guid}")]
    [AllowAnonymous]
    [ResponseCache(Duration = 86400)]
    public ActionResult Cover([FromRoute] Guid id)
    {
        if (library.GetItemById(id) is not MediaBrowser.Controller.Entities.Book { Path: { } path } || !System.IO.File.Exists(path)) return NotFound();
        try { return files.Info(path).Cover is { } c && BookFiles.Piece(path, c) is { } p ? File(p.Data, p.Type) : NotFound(); }
        catch (Exception e) when (e is not OperationCanceledException) { return NotFound(); }
    }

    [HttpGet("{script}.js")]
    [AllowAnonymous]
    [ResponseCache(Duration = 86400)]
    public ActionResult Script([FromRoute] string script)
    {
        // Jellyfin's web page already holds a PDF engine. Its file name changes with every version, so find it.
        if (script == "pdf")
        {
            var web = config.ApplicationPaths.WebPath;
            var file = Directory.Exists(web) ? Directory.EnumerateFiles(web, "node_modules.pdfjs-dist.*.chunk.js").FirstOrDefault() : null;
            return file is null ? NotFound() : PhysicalFile(file, "text/javascript; charset=utf-8");
        }

        var name = script switch { "client" => "books.js", "reader" => "reader.js", _ => null };
        return name is null ? NotFound() : File(GetType().Assembly.GetManifestResourceStream(name)!, "text/javascript; charset=utf-8");
    }
}
