using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Plugin.ForYou;

/// <summary>
/// Adds this plugin's script to Jellyfin's web page while it is being sent. Jellyfin has no hook for home page rows,
/// and changing its files on disk would be undone by every update.
/// </summary>
public class HomePageScript : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(Add);
        next(app);
    };

    private static async Task Add(HttpContext context, RequestDelegate next)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        if (!HttpMethods.IsGet(context.Request.Method)
            || !(path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase)))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        // Ask for the whole, uncompressed page: a "not modified" answer could keep a copy without the script alive.
        foreach (var name in new[] { HeaderNames.AcceptEncoding, HeaderNames.IfNoneMatch, HeaderNames.IfModifiedSince, HeaderNames.Range, HeaderNames.IfRange })
            context.Request.Headers.Remove(name);

        var original = context.Response.Body;
        using var page = new MemoryStream();
        context.Response.Body = page;
        try { await next(context).ConfigureAwait(false); }
        finally { context.Response.Body = original; }

        var bytes = page.ToArray();
        if (context.Response.StatusCode == StatusCodes.Status200OK && context.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
        {
            var html = Encoding.UTF8.GetString(bytes);
            var at = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
            {
                bytes = Encoding.UTF8.GetBytes(html.Insert(at, $"<script defer src=\"../ForYou/client.js?v={Plugin.Instance?.Version}\"></script>"));
                context.Response.Headers.Remove(HeaderNames.ETag);
                context.Response.Headers.Remove(HeaderNames.LastModified);
                context.Response.ContentLength = bytes.Length;
            }
        }

        if (bytes.Length > 0) await original.WriteAsync(bytes, context.RequestAborted).ConfigureAwait(false);
    }
}
