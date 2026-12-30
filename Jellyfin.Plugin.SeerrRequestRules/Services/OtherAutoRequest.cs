using System.Reflection;
using Jellyfin.Plugin.SeerrRequestRules.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SeerrRequestRules.Services;

/// <summary>
/// Jellyfin Enhanced can request next seasons too. While this plugin does it, that one setting is off there, and it's put back
/// afterwards. Nothing else in Jellyfin Enhanced is touched, its movie requests included.
/// </summary>
public class OtherAutoRequest(IPluginManager plugins, StateStore state, ILogger<OtherAutoRequest> logger)
{
    private static readonly Guid Enhanced = Guid.Parse("f69e946a-4b3c-4e9a-8f0a-8d7c1b2c4d9b");

    /// <summary>With how many episodes left Jellyfin Enhanced requests the next season, or 0 when it doesn't.</summary>
    public int EpisodesLeft
    {
        get
        {
            var (_, settings, on) = Find();
            return on?.GetValue(settings) is true && settings!.GetType().GetProperty("AutoSeasonRequestThresholdValue")?.GetValue(settings) is int n ? Math.Clamp(n, 0, 100) : 0;
        }
    }

    /// <summary>What the settings page says about it: "on", "off" or null when it isn't installed.</summary>
    public string? Status() => Find() is (_, { } settings, { } on) ? (on.GetValue(settings) is true ? "on" : "off") : null;

    public void Apply(PluginConfiguration c, bool seerrReady)
    {
        var ours = c.Mode == PluginConfiguration.ModeOn && c.AutoRequest && seerrReady;
        var turnedOff = state.Read(s => s.EnhancedTurnedOff);
        if (!ours && !turnedOff)
        {
            return;
        }

        var (plugin, settings, on) = Find();
        if (plugin is null || settings is null || on is null || on.GetValue(settings) is not bool now || now != ours)
        {
            // Not there, or already as it should be.
            if (!ours && settings is not null)
            {
                state.Change(s => s.EnhancedTurnedOff = false);
            }

            return;
        }

        try
        {
            on.SetValue(settings, !ours);
            plugin.UpdateConfiguration(settings);
        }
        catch (Exception ex) when (ex is TargetInvocationException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            on.SetValue(settings, now);
            logger.LogWarning("Couldn't change Jellyfin Enhanced's setting: {Message}", ex.Message);
            return;
        }

        state.Change(s => s.EnhancedTurnedOff = ours);
        state.Log(new LogLine { Kind = "settings", Title = "Jellyfin Enhanced", Detail = ours ? "Turned off its requests for next seasons, because this plugin makes them now." : "Turned its requests for next seasons back on." });
    }

    private (IHasPluginConfiguration? Plugin, BasePluginConfiguration? Settings, PropertyInfo? On) Find()
    {
        if (plugins.Plugins.FirstOrDefault(p => p.Id == Enhanced && p.Instance is not null)?.Instance is not IHasPluginConfiguration plugin)
        {
            return default;
        }

        var settings = plugin.Configuration;
        var on = settings?.GetType().GetProperty("AutoSeasonRequestEnabled");
        return on?.PropertyType == typeof(bool) && on.CanWrite ? (plugin, settings, on) : default;
    }
}
