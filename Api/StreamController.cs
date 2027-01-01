using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Jellyfin.Plugin.Discover.Services;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Plugin.Discover.Api;

public class WatchRequest
{
    public int? File { get; set; }
}

[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("DiscoverPlugin")]
public class StreamController(Streamer streamer, TorrentEngine engine, DownloadStore store, IChannelManager channels) : ControllerBase
{
    /// <summary>Gets a download ready to watch and reports how far along it is.</summary>
    [HttpPost("Watch/{tag}")]
    public async Task<ActionResult> Watch([FromRoute] string tag, [FromBody, Required] WatchRequest request, CancellationToken ct)
    {
        try
        {
            var builtin = store.All().FirstOrDefault(t => t.Tag == tag)?.Engine == TorrentEngine.Builtin;
            var s = builtin ? await engine.Prepare(tag, request.File, ct).ConfigureAwait(false) : await streamer.Prepare(tag, request.File, ct).ConfigureAwait(false);
            if (s.State == "ready")
            {
                var channel = (await channels.GetChannelsInternalAsync(new MediaBrowser.Model.Channels.ChannelQuery()).ConfigureAwait(false)).Items.First(c => c.Name == StreamChannel.ChannelName);
                var items = await channels.GetChannelItemsInternal(new InternalItemsQuery { ChannelIds = [channel.Id] }, new Progress<double>(), ct).ConfigureAwait(false);
                s.ItemId = items.Items.FirstOrDefault(i => i.ExternalId == $"{tag}-{s.File}")?.Id.ToString("N");
                if (s.ItemId is null) s.State = "checking";
            }

            return Ok(s);
        }
        catch (DiscoverException e) { return StatusCode(422, new { e.Message }); }
    }

    /// <summary>The bytes of a stream. Jellyfin's own video converter reads this and can't sign in, so a random token guards it.</summary>
    [AllowAnonymous]
    [HttpGet("Stream/{token}/{index:int}")]
    [HttpHead("Stream/{token}/{index:int}")]
    public async Task Bytes([FromRoute] string token, [FromRoute] int index)
    {
        var f = streamer.ByToken(token, index);
        var e = f is null ? engine.ByToken(token, index) : null;
        if (f is null && e is null) { Response.StatusCode = StatusCodes.Status404NotFound; return; }
        long size = f?.File.Size ?? e!.File.Length, from = 0, to = size - 1;
        if (RangeHeaderValue.TryParse(Request.Headers.Range.ToString(), out var range) && range.Ranges.Count == 1)
        {
            var r = range.Ranges.First();
            from = r.From ?? Math.Max(0, size - (r.To ?? 0));
            to = r.From is null ? size - 1 : Math.Min(r.To ?? (size - 1), size - 1);
            if (from > to)
            {
                Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                Response.Headers.ContentRange = "bytes */" + size.ToString(CultureInfo.InvariantCulture);
                return;
            }

            Response.StatusCode = StatusCodes.Status206PartialContent;
            Response.Headers.ContentRange = string.Create(CultureInfo.InvariantCulture, $"bytes {from}-{to}/{size}");
        }

        Response.Headers.AcceptRanges = "bytes";
        Response.Headers.CacheControl = "no-store";
        Response.ContentType = "application/octet-stream";
        Response.ContentLength = to - from + 1;
        if (HttpMethods.IsHead(Request.Method)) return;
        // The converter pauses reading when it is far enough ahead; that must not count as a dead connection.
        if (HttpContext.Features.Get<IHttpMinResponseDataRateFeature>() is { } rate) rate.MinDataRate = null;
        var ct = HttpContext.RequestAborted;
        try
        {
            await Response.StartAsync(ct).ConfigureAwait(false);
            // ffmpeg closes its previous connection only once this one has answered, and the engine can't serve this one before that.
            await Response.Body.FlushAsync(ct).ConfigureAwait(false);
            if (f is not null) await streamer.Copy(f, from, to - from + 1, Response.Body, ct).ConfigureAwait(false);
            else await engine.Copy(e!, from, to - from + 1, Response.Body, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception x) when (x is IOException or DiscoverException or ObjectDisposedException) { HttpContext.Abort(); }
    }
}
