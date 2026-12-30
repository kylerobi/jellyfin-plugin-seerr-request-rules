using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.SeerrRequestRules.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    public const string ModeOff = "off";
    public const string ModePreview = "preview";
    public const string ModeOn = "on";

    /// <summary>off, preview (only list what would happen) or on.</summary>
    public string Mode { get; set; } = ModePreview;

    /// <summary>Seconds between two looks at Seerr.</summary>
    public int CheckSeconds { get; set; } = 30;

    /// <summary>Cut requests for several seasons down to the first ones.</summary>
    public bool TrimSeasons { get; set; } = true;

    public int SeasonsPerRequest { get; set; } = 1;

    /// <summary>Decline a later season while the earlier one the same person requested isn't watched far enough.</summary>
    public bool WatchedRule { get; set; } = true;

    /// <summary>How much of a season has to be watched, in percent. Also when the next season is requested.</summary>
    public int WatchPercent { get; set; } = 50;

    /// <summary>Tell people the same in a popup inside Jellyfin.</summary>
    public bool PopupDeclined { get; set; } = true;

    /// <summary>Email people when a later season is declined, with what to watch first. Needs Email Hub.</summary>
    public bool EmailDeclined { get; set; }

    /// <summary>Which requests are approved once they pass: "had" (people who had auto-approve in Seerr), "all" or "none".</summary>
    public string Approve { get; set; } = "had";

    /// <summary>With "all": 4K requests too.</summary>
    public bool Approve4k { get; set; }

    /// <summary>Send requests that failed (Sonarr didn't answer, for example) again.</summary>
    public bool RetryFailed { get; set; } = true;

    public int RetryMinutes { get; set; } = 120;

    /// <summary>Request the next season once someone has watched enough of this one.</summary>
    public bool AutoRequest { get; set; }

    /// <summary>Take auto-approve for shows away in Seerr while the rules are on, since Seerr can't change approved requests.</summary>
    public bool ManageAutoApprove { get; set; } = true;

    /// <summary>Seerr user ids the rules leave alone.</summary>
    public List<int> ExemptUsers { get; set; } = new();

    /// <summary>Seerr user ids no next season is requested for.</summary>
    public List<int> NoAutoRequestUsers { get; set; } = new();

    /// <summary>Shows left alone, one per line. Part of the title is enough.</summary>
    public string SkipTitles { get; set; } = string.Empty;

    /// <summary>Id of another plugin to take Seerr's address and key from (empty = use the ones typed here).</summary>
    public string SeerrSourcePluginId { get; set; } = string.Empty;

    /// <summary>Address Seerr answers on, reachable from the Jellyfin server (e.g. http://seerr:5055).</summary>
    public string SeerrUrl { get; set; } = string.Empty;

    /// <summary>Seerr's API key. Stays on the server.</summary>
    public string SeerrApiKey { get; set; } = string.Empty;

    public bool Skips(string title) => SkipTitles
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Any(t => title.Contains(t, StringComparison.OrdinalIgnoreCase));
}
