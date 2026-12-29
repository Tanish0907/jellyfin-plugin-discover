using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Jellyfin.Plugin.Discover.Services;

namespace Jellyfin.Plugin.Discover;

public class PluginConfiguration : BasePluginConfiguration
{
    public string JackettUrl { get; set; } = "http://jackett:9117";
    public string JackettApiKey { get; set; } = string.Empty;
    public string QbitUrl { get; set; } = "http://qbittorrent:8080";
    public string QbitUsername { get; set; } = "admin";
    public string QbitPassword { get; set; } = string.Empty;
    public string QbitCategory { get; set; } = "jellyfin";

    /// <summary>Download folder as qBittorrent sees it.</summary>
    public string QbitDownloadPath { get; set; } = "/downloads";

    /// <summary>The same folder as Jellyfin sees it.</summary>
    public string LocalDownloadPath { get; set; } = "/media/Downloads";
    public string MoviesPath { get; set; } = "/media/Movies";
    public string ShowsPath { get; set; } = "/media/Shows";
    public string MusicPath { get; set; } = "/media/Music";
    public string BooksPath { get; set; } = "/media/Books";

    /// <summary>Optional folder for unfinished downloads (ideally on a fast SSD), as qBittorrent sees it. Empty when not used.</summary>
    public string QbitIncompletePath { get; set; } = string.Empty;

    /// <summary>The same unfinished-downloads folder, as Jellyfin sees it.</summary>
    public string LocalIncompletePath { get; set; } = string.Empty;
    public bool AutoImport { get; set; } = true;
    public int IndexerTimeoutSeconds { get; set; } = 40;

    /// <summary>Re-encode finished films and episodes to HEVC on the GPU, to save space in the library.</summary>
    public bool CompressVideos { get; set; }

    /// <summary>ffmpeg video encoder: hevc_nvenc (NVIDIA), hevc_qsv (Intel), hevc_vaapi (AMD/Intel) or libx265 (CPU).</summary>
    public string CompressEncoder { get; set; } = "hevc_nvenc";

    /// <summary>Constant quality, lower is better and bigger. 24–28 suits most films.</summary>
    public int CompressQuality { get; set; } = 26;

    /// <summary>Stream with the built-in torrent engine (fast start and seeking). Off sends streams to qBittorrent as before.</summary>
    public bool StreamEngine { get; set; } = true;

    /// <summary>Port the built-in engine listens on for peers (TCP and UDP). Publish it from the container for faster streams.</summary>
    public int StreamPort { get; set; } = 6882;
}

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths paths, IXmlSerializer xml) : base(paths, xml) => Instance = this;

    public static Plugin? Instance { get; private set; }

    public override string Name => "Discover";

    public override string Description => "Search for movies, shows, music and books, pick a release from Jackett and send it to qBittorrent.";

    public override Guid Id => Guid.Parse("5b0c7d0e-7a43-4f0c-9a52-3f6f0d1c8e27");

    public IEnumerable<PluginPageInfo> GetPages()
    {
        var ns = GetType().Namespace + ".Web.";
        return
        [
            new PluginPageInfo { Name = "Discover", DisplayName = "Discover", EmbeddedResourcePath = ns + "discover.html", EnableInMainMenu = true, MenuIcon = "travel_explore" },
            new PluginPageInfo { Name = "discover.js", EmbeddedResourcePath = ns + "discover.js" },
            new PluginPageInfo { Name = "DiscoverSettings", DisplayName = "Discover settings", EmbeddedResourcePath = ns + "settings.html" },
            new PluginPageInfo { Name = "discoversettings.js", EmbeddedResourcePath = ns + "settings.js" }
        ];
    }
}

public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost host)
    {
        services.AddSingleton<JackettClient>();
        services.AddSingleton<QbitClient>();
        services.AddSingleton<SearchJobs>();
        services.AddSingleton<DownloadStore>();
        services.AddSingleton<Importer>();
        services.AddSingleton<Streamer>();
        services.AddSingleton<TorrentEngine>();
        services.AddSingleton<TmdbDirect>();
        services.AddSingleton<MediaBrowser.Controller.Channels.IChannel, StreamChannel>();
        services.AddHostedService<ImportWorker>();
        services.AddSingleton<Compressor>();
        services.AddHostedService(p => p.GetRequiredService<Compressor>());
    }
}
