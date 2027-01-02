using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Books;

public class Plugin : BasePlugin<BasePluginConfiguration>
{
    public Plugin(IApplicationPaths paths, IXmlSerializer xml) : base(paths, xml) => Instance = this;

    public static Plugin? Instance { get; private set; }

    public override string Name => "Books";

    public override string Description => "A better reader for books, comics and PDFs, and recommendations on the Books page.";

    public override Guid Id => Guid.Parse("e4d2b7c9-51a8-4f06-9c3e-2b7a6d80f315");
}

public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost host)
    {
        services.AddSingleton<BookFiles>();
        services.AddSingleton<ReadingStore>();
        services.AddSingleton<Catalogue>();
        services.AddSingleton<Shelves>();
        services.AddSingleton<IStartupFilter, PageScript>();
    }
}
