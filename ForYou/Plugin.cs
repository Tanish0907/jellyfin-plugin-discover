using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.ForYou;

public class Plugin : BasePlugin<BasePluginConfiguration>
{
    public Plugin(IApplicationPaths paths, IXmlSerializer xml) : base(paths, xml) => Instance = this;

    public static Plugin? Instance { get; private set; }

    public override string Name => "For You";

    public override string Description => "Recommendations on Jellyfin's home page. Pick one and get it with Discover, without leaving the page.";

    public override Guid Id => Guid.Parse("8f2f6a0e-3d5b-4c53-9a43-6e1f0b7c2d94");
}

public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost host)
    {
        services.AddSingleton<Tmdb>();
        services.AddSingleton<HiddenTitles>();
        services.AddSingleton<Recommender>();
        services.AddSingleton<IStartupFilter, HomePageScript>();
    }
}
