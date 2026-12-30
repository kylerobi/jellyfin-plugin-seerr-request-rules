using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Jellyfin.Plugin.SeerrRequestRules.Configuration;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.SeerrRequestRules.Services;

/// <summary>Requests the next season for someone who has watched enough of this one.</summary>
public class NextSeason(SeerrClient seerr, StateStore state, WatchProgress watch, AutoApprove people)
{
    /// <summary>How long a season that can't be requested yet (a used-up limit, not aired) is remembered.</summary>
    private static readonly TimeSpan Remember = TimeSpan.FromDays(365);

    private readonly ConcurrentQueue<Wanted> _stopped = new();

    /// <summary>
    /// Someone stopped an episode. Only real watching counts: marking a show as played, or a sync from another service, would
    /// otherwise request seasons of everything at once.
    /// </summary>
    public bool Notice(UserDataSaveEventArgs e)
    {
        var c = Plugin.Instance!.Configuration;
        if (e.SaveReason != UserDataSaveReason.PlaybackFinished || c.Mode == PluginConfiguration.ModeOff || !c.AutoRequest
            || e.Item is not Episode { ParentIndexNumber: > 0 } episode || episode.SeriesId == Guid.Empty)
        {
            return false;
        }

        _stopped.Enqueue(new Wanted { UserId = e.UserId, SeriesId = episode.SeriesId, Season = episode.ParentIndexNumber!.Value });
        return true;
    }

    public async Task RunAsync(PluginConfiguration c, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var due = new List<Wanted>();
        while (_stopped.TryDequeue(out var w))
        {
            due.Add(w);
        }

        if (!c.AutoRequest)
        {
            return;
        }

        due.AddRange(state.Read(s => s.Wanted.Where(w => w.NextTry <= now).ToList()));
        foreach (var w in due.DistinctBy(w => (w.UserId, w.SeriesId, w.Season)))
        {
            DateTime? later;
            try
            {
                later = await TryAsync(c, w, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or SeerrException or InvalidOperationException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                later = now.AddMinutes(10);
            }

            var known = state.Read(s => s.Wanted.FirstOrDefault(x => Same(x, w)));
            if (known is null && later is null)
            {
                continue;
            }

            state.Change(s =>
            {
                s.Wanted.RemoveAll(x => Same(x, w));
                var since = known?.Since ?? w.Since;
                if (later is { } at && since > now - Remember)
                {
                    s.Wanted.Add(new Wanted { UserId = w.UserId, SeriesId = w.SeriesId, Season = w.Season, Since = since, NextTry = at });
                }
            });
        }
    }

    private static bool Same(Wanted a, Wanted b) => a.UserId == b.UserId && a.SeriesId == b.SeriesId && a.Season == b.Season;

    /// <summary>Returns when to try again, or null when this is settled.</summary>
    private async Task<DateTime?> TryAsync(PluginConfiguration c, Wanted w, CancellationToken ct)
    {
        var next = w.Season + 1;
        if (watch.Series(w.SeriesId) is not { } series || c.Skips(series.Name ?? string.Empty)
            || !int.TryParse(series.GetProviderId(MetadataProvider.Tmdb), NumberStyles.None, CultureInfo.InvariantCulture, out var tmdb))
        {
            return null;
        }

        var key = $"{w.UserId:N}|{tmdb}|{next}";
        if (state.Read(s => s.Requested.Contains(key)))
        {
            return null;
        }

        var shows = watch.Find(tmdb, null, w.SeriesId);
        var p = watch.Read(shows, w.UserId, w.Season);
        var far = Math.Max(p.Played, p.FurthestPlayed);
        if (!RequestRules.Reached(c, far, p.Total) || watch.Read(shows, w.UserId, next).Total > 0)
        {
            return null;
        }

        var user = Find(w.UserId);
        if (user is null && people.UsersRead < DateTimeOffset.UtcNow.AddMinutes(-1))
        {
            await people.ReadUsersAsync(ct).ConfigureAwait(false);
            user = Find(w.UserId);
        }

        if (user is null || c.NoAutoRequestUsers.Contains(user.Id))
        {
            return null;
        }

        var show = await seerr.ShowAsync(tmdb, ct).ConfigureAwait(false);
        // A season that is still arriving isn't half watched because half of what's there is.
        var episodes = Math.Max(p.Total, show.Seasons.FirstOrDefault(s => s.Number == w.Season)?.Episodes ?? 0);
        if (c.Skips(show.Title) || !RequestRules.Reached(c, far, episodes) || show.Seasons.FirstOrDefault(s => s.Number == next && s.Episodes > 0) is not { Aired: { } aired })
        {
            return null;
        }

        // 1 is unknown and 7 is deleted; anything else is requested, on its way or there.
        if ((show.Status.TryGetValue(next, out var status) && status is not (0 or 1 or 7)) || show.Requests.Any(r => !r.Is4k && r.Seasons.Contains(next) && Counts(r, user)))
        {
            return null;
        }

        var name = RequestRules.Name([next]);
        var preview = c.Mode != PluginConfiguration.ModeOn;
        void Log(string kind, string detail, int? id = null, bool once = true) =>
            state.Log(new LogLine { Kind = kind, Title = show.Title, User = user.Name, Detail = detail, RequestId = id, Preview = preview }, once);

        if (aired > DateOnly.FromDateTime(DateTime.UtcNow))
        {
            Log("waiting", $"{name} is requested when it starts on {aired:yyyy-MM-dd}.");
            return aired.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        }

        var why = $"{name} (watched {p.Played} of {episodes} episodes of season {w.Season})";
        if (preview)
        {
            Log("requested", why);
            return null;
        }

        int? id;
        try
        {
            id = await seerr.RequestSeasonAsync(user.Id, tmdb, next, ct).ConfigureAwait(false);
        }
        catch (SeerrException ex) when (ex.Status == HttpStatusCode.Forbidden)
        {
            if (ex.Message.Contains("Quota", StringComparison.OrdinalIgnoreCase))
            {
                Log("waiting", $"{name} is requested once their request limit allows it.");
                return DateTime.UtcNow.AddHours(1);
            }

            Log("failed", $"{name}: {ex.Message}");
            return null;
        }

        state.Change(s => s.Requested.Add(key));
        state.ForgetNotice(w.UserId, tmdb, name);
        if (id is not null)
        {
            Log("requested", why, id, false);
        }

        return null;
    }

    private SeerrUser? Find(Guid jellyfinId) => people.Users.FirstOrDefault(u => u.JellyfinId == jellyfinId);

    /// <summary>Whether a request settles a season. One that an administrator declined for this person does, one this plugin declined doesn't.</summary>
    private bool Counts(SeerrRequest r, SeerrUser user) => r.Status switch
    {
        RequestStatus.Declined => r.By.Id == user.Id && !state.Read(s => s.Declined.Contains(r.Id)),
        RequestStatus.Completed => false,
        _ => true
    };
}
