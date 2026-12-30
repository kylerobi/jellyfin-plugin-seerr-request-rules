using Jellyfin.Plugin.SeerrRequestRules.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.SeerrRequestRules;

public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddTransient<SameHostRedirects>();
        serviceCollection.AddHttpClient(SameHostRedirects.ClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<SameHostRedirects>();
        serviceCollection.AddSingleton<SeerrSource>();
        serviceCollection.AddSingleton<SeerrClient>();
        serviceCollection.AddSingleton<StateStore>();
        serviceCollection.AddSingleton<WatchProgress>();
        serviceCollection.AddSingleton<OtherAutoRequest>();
        serviceCollection.AddSingleton<DeclineMail>();
        serviceCollection.AddSingleton<RequestRules>();
        serviceCollection.AddSingleton<AutoApprove>();
        serviceCollection.AddSingleton<NextSeason>();
        serviceCollection.AddSingleton<WebHooks>();
        serviceCollection.AddTransient<IStartupFilter, WebHooksStartupFilter>();
        serviceCollection.AddSingleton<Worker>();
        serviceCollection.AddHostedService(p => p.GetRequiredService<Worker>());
    }
}
