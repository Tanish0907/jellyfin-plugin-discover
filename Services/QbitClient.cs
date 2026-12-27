using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Jellyfin.Plugin.Discover.Services;

public class Torrent
{
    public string Hash { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public double Progress { get; set; }
    public long Size { get; set; }
    public long Speed { get; set; }
    public long Eta { get; set; }
    public int Seeds { get; set; }
    public string SavePath { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = [];
}

public record TorrentFile(string Name, long Size, bool Wanted);

public sealed class QbitClient : IDisposable
{
    private readonly SemaphoreSlim _login = new(1, 1);
    private HttpClient? _http;
    private string _signedInAs = string.Empty;

    private static PluginConfiguration Config => Plugin.Instance!.Configuration;

    public void Dispose() { _http?.Dispose(); _login.Dispose(); }

    private async Task<HttpClient> Client(bool renew, CancellationToken ct)
    {
        var c = Config;
        var identity = $"{c.QbitUrl}\n{c.QbitUsername}\n{c.QbitPassword}";
        await _login.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!renew && _http is not null && _signedInAs == identity) return _http;
            if (string.IsNullOrWhiteSpace(c.QbitPassword)) throw new DiscoverException("Add your qBittorrent sign-in in Discover settings.");
            if (!Uri.TryCreate(c.QbitUrl.TrimEnd('/') + "/", UriKind.Absolute, out var root)) throw new DiscoverException("The qBittorrent address isn't valid.");
            var http = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() }) { BaseAddress = root, Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.Referrer = root;
            using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = c.QbitUsername, ["password"] = c.QbitPassword });
            using var res = await http.PostAsync("api/v2/auth/login", form, ct).ConfigureAwait(false);
            var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (res.StatusCode == HttpStatusCode.Forbidden) throw new DiscoverException("qBittorrent has blocked sign-ins for now after too many wrong attempts.");
            if (!res.IsSuccessStatusCode || text.StartsWith("Fails", StringComparison.Ordinal)) throw new DiscoverException("qBittorrent rejected the username or password.");
            _http = http;
            _signedInAs = identity;
            return http;
        }
        catch (HttpRequestException) { throw new DiscoverException("Can't reach qBittorrent. Check its address in Discover settings."); }
        finally { _login.Release(); }
    }

    private async Task<(HttpStatusCode Code, string Text)> Send(Func<HttpRequestMessage> make, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var http = await Client(attempt > 0, ct).ConfigureAwait(false);
            try
            {
                using var req = make();
                using var res = await http.SendAsync(req, ct).ConfigureAwait(false);
                if (res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized && attempt == 0) continue;
                return (res.StatusCode, await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
            catch (HttpRequestException) { throw new DiscoverException("Can't reach qBittorrent."); }
        }
    }

    public async Task<string> Version(CancellationToken ct) => (await Send(() => new(HttpMethod.Get, "api/v2/app/version"), ct).ConfigureAwait(false)).Text;

    public async Task Add(string? magnet, byte[]? file, string tag, CancellationToken ct)
    {
        var (code, text) = await Send(() =>
        {
            var form = new MultipartFormDataContent();
            if (magnet is not null) form.Add(new StringContent(magnet), "urls");
            if (file is not null)
            {
                var part = new ByteArrayContent(file);
                part.Headers.ContentType = new MediaTypeHeaderValue("application/x-bittorrent");
                form.Add(part, "torrents", "release.torrent");
            }

            form.Add(new StringContent(Config.QbitCategory), "category");
            form.Add(new StringContent(tag), "tags");
            form.Add(new StringContent(Config.QbitDownloadPath), "savepath");
            form.Add(new StringContent("false"), "autoTMM");
            return new HttpRequestMessage(HttpMethod.Post, "api/v2/torrents/add") { Content = form };
        }, ct).ConfigureAwait(false);
        if ((int)code >= 400 || text.StartsWith("Fails", StringComparison.Ordinal)) throw new DiscoverException("qBittorrent didn't accept this torrent. It may already be in your list.");
    }

    public async Task<List<Torrent>> List(CancellationToken ct)
    {
        var (code, text) = await Send(() => new(HttpMethod.Get, "api/v2/torrents/info?category=" + Uri.EscapeDataString(Config.QbitCategory)), ct).ConfigureAwait(false);
        if (code != HttpStatusCode.OK) throw new DiscoverException("qBittorrent didn't return its list.");
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.EnumerateArray().Select(x => new Torrent
        {
            Hash = x.GetProperty("hash").GetString()!, Name = x.GetProperty("name").GetString()!, State = x.GetProperty("state").GetString()!,
            Progress = x.GetProperty("progress").GetDouble(), Size = x.GetProperty("size").GetInt64(), Speed = x.GetProperty("dlspeed").GetInt64(), Eta = x.GetProperty("eta").GetInt64(),
            Seeds = x.GetProperty("num_seeds").GetInt32(), SavePath = x.GetProperty("save_path").GetString()!,
            Tags = x.GetProperty("tags").GetString()!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList()
        }).ToList();
    }

    public async Task<List<TorrentFile>> Files(string hash, CancellationToken ct)
    {
        var (_, text) = await Send(() => new(HttpMethod.Get, "api/v2/torrents/files?hash=" + Uri.EscapeDataString(hash)), ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.EnumerateArray().Select(x => new TorrentFile(x.GetProperty("name").GetString()!, x.GetProperty("size").GetInt64(), x.GetProperty("priority").GetInt32() != 0)).ToList();
    }

    /// <summary>pause, resume or remove. Removing never deletes the downloaded files.</summary>
    public async Task Act(string hash, string action, CancellationToken ct)
    {
        // qBittorrent 5 renamed pause/resume to stop/start.
        string[] names = action switch { "pause" => ["stop", "pause"], "resume" => ["start", "resume"], "remove" => ["delete"], _ => throw new DiscoverException("Unknown action.") };
        foreach (var name in names)
        {
            var (code, _) = await Send(() => new(HttpMethod.Post, "api/v2/torrents/" + name)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["hashes"] = hash, ["deleteFiles"] = "false" })
            }, ct).ConfigureAwait(false);
            if ((int)code < 400) return;
        }

        throw new DiscoverException("qBittorrent didn't accept that.");
    }
}
