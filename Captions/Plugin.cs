using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Captions;

public class Plugin : BasePlugin<BasePluginConfiguration>
{
    public Plugin(IApplicationPaths paths, IXmlSerializer xml) : base(paths, xml) => Instance = this;

    public static Plugin? Instance { get; private set; }

    public override string Name => "Captions";

    public override string Description => "Finds captions for movies and shows on the internet and adds them to your library. No account needed.";

    public override Guid Id => Guid.Parse("c1a7e5d2-4b86-4f39-8e0d-5a9b3c72f614");
}

public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost host)
    {
        services.AddSingleton<CaptionSource>();
        // Also makes the source available to Jellyfin's own "Edit subtitles" window and "Download missing subtitles" task.
        services.AddSingleton<ISubtitleProvider, CaptionProvider>();
        services.AddSingleton<IStartupFilter, PageScript>();
    }
}
