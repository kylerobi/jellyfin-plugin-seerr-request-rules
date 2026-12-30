using Jellyfin.Plugin.SeerrRequestRules.Configuration;
using MediaBrowser.Common.Plugins;

namespace Jellyfin.Plugin.SeerrRequestRules.Services;

/// <summary>
/// Reads Seerr's address and API key from another installed plugin that already has them, so the key doesn't have to be
/// typed twice. Only the server ever sees the key; the settings page just names the plugin.
/// </summary>
public class SeerrSource
{
    /// <summary>Plugins known to hold a Seerr address and key: id, name, and the names of their two settings.</summary>
    private static readonly (Guid Id, string Name, string UrlProperty, string KeyProperty)[] Known =
    {
        (Guid.Parse("e7320961-a331-4df7-83c5-419a2475020b"), "Account Requests", "SeerrUrl", "SeerrApiKey"),
        (Guid.Parse("74fd02ad-e01a-4833-b88b-d85d8cf59157"), "Password Reset", "SeerrUrl", "SeerrApiKey"),
        (Guid.Parse("e78845b2-a6c7-4435-8fee-010c030069be"), "Email Hub", "SeerrUrl", "SeerrApiKey"),
        (Guid.Parse("3c6f1d2e-8a47-4b59-9e0d-5b7a2f1c4d86"), "Seerr Quota", "SeerrUrl", "SeerrApiKey"),
        (Guid.Parse("f69e946a-4b3c-4e9a-8f0a-8d7c1b2c4d9b"), "Jellyfin Enhanced", "JellyseerrUrls", "JellyseerrApiKey"),
    };

    private readonly IPluginManager _plugins;

    public SeerrSource(IPluginManager plugins)
    {
        _plugins = plugins;
    }

    /// <summary>Installed plugins that have both an address and a key saved. Names and addresses only, never the key.</summary>
    public IEnumerable<object> Available()
    {
        foreach (var k in Known)
        {
            if (Read(k.Id, k.UrlProperty, k.KeyProperty) is { } found)
            {
                yield return new { id = k.Id.ToString(), name = k.Name, url = found.Url };
            }
        }
    }

    /// <summary>The settings to use: the chosen plugin's address and key, or the ones typed on this plugin's page.</summary>
    public PluginConfiguration Resolve(PluginConfiguration config)
    {
        if (!Guid.TryParse(config.SeerrSourcePluginId, out var id))
        {
            return config;
        }

        foreach (var k in Known)
        {
            if (k.Id == id && Read(k.Id, k.UrlProperty, k.KeyProperty) is { } found)
            {
                return new PluginConfiguration { SeerrUrl = found.Url, SeerrApiKey = found.Key };
            }
        }

        // The chosen plugin was removed or has no key any more: fall back to what was typed here.
        return config;
    }

    private (string Url, string Key)? Read(Guid id, string urlProperty, string keyProperty)
    {
        try
        {
            var instance = _plugins.Plugins.FirstOrDefault(p => p.Id == id)?.Instance;
            var settings = instance?.GetType().GetProperty("Configuration")?.GetValue(instance);
            if (settings is null)
            {
                return null;
            }

            var url = settings.GetType().GetProperty(urlProperty)?.GetValue(settings) as string;
            var key = settings.GetType().GetProperty(keyProperty)?.GetValue(settings) as string;
            // Jellyfin Enhanced keeps several addresses, one per line; the first is the main one.
            url = url?.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            return string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(key) ? null : (url, key.Trim());
        }
        catch (Exception ex) when (ex is System.Reflection.TargetInvocationException or InvalidCastException or NullReferenceException)
        {
            return null;
        }
    }
}
