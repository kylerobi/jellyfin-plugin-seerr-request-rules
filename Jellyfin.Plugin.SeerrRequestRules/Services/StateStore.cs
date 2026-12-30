using System.Text.Json;
using Jellyfin.Plugin.SeerrRequestRules.Data;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SeerrRequestRules.Services;

/// <summary>One line on the Activity tab.</summary>
public class LogLine
{
    public DateTime Utc { get; set; } = DateTime.UtcNow;

    /// <summary>trimmed, declined, emailed, approved, requested, retried, waiting, settings, failed or info.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Only what would have happened.</summary>
    public bool Preview { get; set; }

    public string? Title { get; set; }

    public string? User { get; set; }

    public string? Detail { get; set; }

    public int? RequestId { get; set; }
}

/// <summary>Permissions taken away in Seerr, and the ones given instead, so they can be put back.</summary>
public class Taken
{
    public Permissions Removed { get; set; }

    public Permissions Added { get; set; }

    /// <summary>The Jellyfin account, to be sure an id still means the same person.</summary>
    public Guid? JellyfinId { get; set; }

    public DateTimeOffset Utc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>What someone is told about a declined season, in the email and in the popup. The title stands between Before and After.</summary>
public class Notice
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>The Jellyfin account it's for.</summary>
    public Guid UserId { get; set; }

    /// <summary>Which show and season it's about.</summary>
    public string About { get; set; } = string.Empty;

    public DateTime Utc { get; set; } = DateTime.UtcNow;

    public string Before { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string After { get; set; } = string.Empty;

    public List<string> More { get; set; } = new();

    public static string For(int tmdbId, string what) => $"{tmdbId}:{what}";
}

/// <summary>A next season that couldn't be requested yet.</summary>
public class Wanted
{
    public Guid UserId { get; set; }

    public Guid SeriesId { get; set; }

    /// <summary>The season that was watched.</summary>
    public int Season { get; set; }

    public DateTime Since { get; set; } = DateTime.UtcNow;

    public DateTime NextTry { get; set; }
}

public class State
{
    /// <summary>By Seerr user id.</summary>
    public Dictionary<int, Taken> AutoApprove { get; set; } = new();

    /// <summary>The same for what new people get.</summary>
    public Taken? AutoApproveDefault { get; set; }

    public List<Wanted> Wanted { get; set; } = new();

    /// <summary>Next seasons that were dealt with ("user|show|season"), so one an administrator removes isn't requested again.</summary>
    public List<string> Requested { get; set; } = new();

    /// <summary>Requests this plugin declined, as opposed to an administrator.</summary>
    public List<int> Declined { get; set; } = new();

    /// <summary>Popups that weren't shown yet.</summary>
    public List<Notice> Notices { get; set; } = new();

    /// <summary>Whether Jellyfin Enhanced's own next-season requests were turned off by this plugin.</summary>
    public bool EnhancedTurnedOff { get; set; }

    /// <summary>Seerr's default limits from before they were first changed here.</summary>
    public Quotas? QuotasBefore { get; set; }

    public List<LogLine> Log { get; set; } = new();
}

/// <summary>What the plugin has to remember, in state.json in its data folder.</summary>
public class StateStore
{
    private const int MaxLog = 500;
    private const int MaxIds = 5000;

    private readonly object _lock = new();
    private readonly string _path;
    private readonly ILogger<StateStore> _logger;
    private readonly State _state = new();

    public StateStore(IApplicationPaths paths, ILogger<StateStore> logger)
    {
        _logger = logger;
        var dir = Path.Combine(paths.PluginConfigurationsPath, "SeerrRequestRules");
        _path = Path.Combine(dir, "state.json");
        try
        {
            Directory.CreateDirectory(dir);
            if (File.Exists(_path))
            {
                _state = JsonSerializer.Deserialize<State>(File.ReadAllText(_path)) ?? new();
            }
        }
        catch (JsonException ex)
        {
            // It says whose permissions to put back, so keep it for a look by hand.
            var copy = _path + ".broken";
            File.Copy(_path, copy, true);
            PrivateFile.Restrict(copy);
            _logger.LogError("{Path} can't be read, starting without it. A copy is kept as {Copy}: {Message}", _path, copy, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError("{Path} can't be read: {Message}", _path, ex.Message);
        }
    }

    public T Read<T>(Func<State, T> read)
    {
        lock (_lock)
        {
            return read(_state);
        }
    }

    /// <summary>Drops a popup nobody saw yet, because that season is fine now.</summary>
    public void ForgetNotice(Guid? userId, int tmdbId, string what)
    {
        var about = Notice.For(tmdbId, what);
        if (Read(s => s.Notices.Exists(n => n.UserId == userId && n.About == about)))
        {
            Change(s => s.Notices.RemoveAll(n => n.UserId == userId && n.About == about));
        }
    }

    public void Change(Action<State> change)
    {
        lock (_lock)
        {
            change(_state);
            Trim(_state.Log, MaxLog);
            Trim(_state.Notices, MaxLog);
            Trim(_state.Requested, MaxIds);
            Trim(_state.Declined, MaxIds);
            try
            {
                PrivateFile.Write(_path, JsonSerializer.Serialize(_state));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError("Couldn't save {Path}: {Message}", _path, ex.Message);
            }
        }
    }

    /// <summary>Adds a line to the Activity tab. With <paramref name="once"/>, not when the same line is there already.</summary>
    public void Log(LogLine line, bool once = false)
    {
        lock (_lock)
        {
            if (once && _state.Log.Any(l => l.Kind == line.Kind && l.Preview == line.Preview && l.RequestId == line.RequestId
                && l.Title == line.Title && l.User == line.User && l.Detail == line.Detail))
            {
                return;
            }

            Change(s => s.Log.Add(line));
        }
    }

    private static void Trim<T>(List<T> list, int most)
    {
        if (list.Count > most)
        {
            list.RemoveRange(0, list.Count - most);
        }
    }
}
