using Jellyfin.Plugin.SeerrRequestRules.Configuration;
using Jellyfin.Plugin.SeerrRequestRules.Data;
using Jellyfin.Plugin.SeerrRequestRules.Services;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.SeerrRequestRules;

/// <summary>Rules for show requests in Seerr: one season at a time, and the next one once enough was watched.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        PrivateFile.Restrict(ConfigurationFilePath);
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Seerr Request Rules";

    public override string Description => "Keeps show requests in Seerr to one season at a time, lets people have the next season once they've watched enough of the last, and can request it for them.";

    public override Guid Id => Guid.Parse("33090544-56ef-4e97-a06f-ade6e0970494");

    /// <summary>The settings hold the Seerr key, so keep the file private however it was created.</summary>
    public override void SaveConfiguration(PluginConfiguration config)
    {
        base.SaveConfiguration(config);
        PrivateFile.Restrict(ConfigurationFilePath);
    }

    /// <summary>Without the plugin nobody would approve these requests, so Seerr gets its own settings back. Not called for updates.</summary>
    public override void OnUninstalling()
    {
        Worker.Current?.PutEverythingBack(TimeSpan.FromSeconds(20));
        base.OnUninstalling();
    }

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo
        {
            Name = Name,
            DisplayName = Name,
            EmbeddedResourcePath = $"{GetType().Namespace}.Web.configPage.html",
            EnableInMainMenu = true,
            MenuIcon = "rule"
        }
    ];
}
