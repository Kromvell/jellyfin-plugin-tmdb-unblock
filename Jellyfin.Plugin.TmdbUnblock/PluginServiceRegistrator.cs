using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.TmdbUnblock;

/// <summary>Registers the plugin services.</summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        // Every server-side download (library scans, picked images) goes through this client.
        serviceCollection.AddTransient<TmdbSniHandler>();
        serviceCollection.AddHttpClient(NamedClient.Default).AddHttpMessageHandler<TmdbSniHandler>();

        // Stock "Search images" dialog: proxied thumbnails and mapping back on download.
        serviceCollection.Configure<MvcOptions>(options => options.Filters.Add(new RemoteImageFilter()));
    }
}
