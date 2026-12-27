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
    public bool AutoImport { get; set; } = true;
    public int IndexerTimeoutSeconds { get; set; } = 40;
}

public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths paths, IXmlSerializer xml) : base(paths, xml) => Instance = this;

    public static Plugin? Instance { get; private set; }

    public override string Name => "Discover";

    public override string Description => "Search for movies and shows, pick a release from Jackett and send it to qBittorrent.";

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
        services.AddSingleton<MediaBrowser.Controller.Channels.IChannel, StreamChannel>();
        services.AddHostedService<ImportWorker>();
    }
}
