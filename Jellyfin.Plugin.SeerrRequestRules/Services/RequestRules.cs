using System.Collections.Concurrent;
using System.Net;
using Jellyfin.Plugin.SeerrRequestRules.Configuration;

namespace Jellyfin.Plugin.SeerrRequestRules.Services;

/// <summary>Goes over the show requests that wait for approval: declines, trims and approves them. Also sends failed ones again.</summary>
public class RequestRules(SeerrClient seerr, StateStore state, WatchProgress watch, OtherAutoRequest other, DeclineMail mail)
{
    // Seerr's own numbers for a season that is partly there, there, or was there.
    private static readonly int[] Seen = [4, 5, 7];

    private readonly ConcurrentDictionary<int, (DateTimeOffset First, int Tries, DateTimeOffset Next)> _failed = new();
    private DateTimeOffset _nextFailedCheck;

    public async Task RunAsync(PluginConfiguration c, CancellationToken ct)
    {
        if (await seerr.PendingCountAsync(ct).ConfigureAwait(false) > 0)
        {
            var declined = new List<Declined>();
            try
            {
                await PendingAsync(c, declined, ct).ConfigureAwait(false);
            }
            finally
            {
                // Also when Seerr stopped answering halfway: these were declined already.
                mail.Send(c, declined);
            }
        }

        if (c.RetryFailed && DateTimeOffset.UtcNow >= _nextFailedCheck)
        {
            _nextFailedCheck = DateTimeOffset.UtcNow.AddMinutes(1);
            await RetryAsync(c, ct).ConfigureAwait(false);
        }
    }

    private async Task PendingAsync(PluginConfiguration c, List<Declined> declined, CancellationToken ct)
    {
        foreach (var r in await seerr.RequestsAsync("pending", null, ct).ConfigureAwait(false))
        {
            if (LeftAlone(c, r.By))
            {
                continue;
            }

            try
            {
                await HandleAsync(c, r, declined, ct).ConfigureAwait(false);
            }
            catch (SeerrException ex) when (ex.Status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
            {
                // Only this one: a show that TMDB doesn't know any more must not hold up the others.
                Log(c, "waiting", r, null, ex.Message + " Trying again.", true);
            }
        }
    }

    public static bool LeftAlone(PluginConfiguration c, SeerrUser u) => u.IsAdmin || c.ExemptUsers.Contains(u.Id);

    /// <summary>The seasons of a request that may stay.</summary>
    private static IReadOnlyList<int> Kept(PluginConfiguration c, IReadOnlyList<int> seasons)
    {
        var most = Math.Clamp(c.SeasonsPerRequest, 1, 100);
        var real = seasons.Where(s => s > 0).ToList();
        return c.TrimSeasons && real.Count > most ? real.Take(most).ToList() : seasons;
    }

    private async Task HandleAsync(PluginConfiguration c, SeerrRequest r, List<Declined> declined, CancellationToken ct)
    {
        var show = await seerr.ShowAsync(r.TmdbId, ct).ConfigureAwait(false);
        if (c.Skips(show.Title))
        {
            return;
        }

        var keep = Kept(c, r.Seasons);
        var (allowed, why, earlier, progress) = c.WatchedRule ? Watched(c, r, keep, show) : (true, null, 0, null);
        var trim = keep.Count < r.Seasons.Count;
        var approve = allowed && Approves(c, r);
        if (allowed && !trim && !approve)
        {
            return;
        }

        var live = c.Mode == PluginConfiguration.ModeOn;
        if (live)
        {
            // An administrator may have changed or answered it in the meantime.
            var now = await seerr.RequestAsync(r.Id, ct).ConfigureAwait(false);
            if (now is not { Status: RequestStatus.Pending } || !now.Seasons.SequenceEqual(r.Seasons))
            {
                return;
            }

            r = now with { TmdbId = r.TmdbId };
        }

        if (!allowed)
        {
            if (live)
            {
                await seerr.DeclineAsync(r.Id, ct).ConfigureAwait(false);
                state.Change(s => s.Declined.Add(r.Id));
                var next = c.AutoRequest && !c.NoAutoRequestUsers.Contains(r.By.Id) && keep is [var only] && only == earlier + 1;
                declined.Add(new Declined(r.By, r.TmdbId, show.Title, Name(keep), earlier, progress, next));
            }

            Log(c, "declined", r, show.Title, $"{Name(keep)}: {why}", !live);
            return;
        }

        if (live)
        {
            state.ForgetNotice(r.By.JellyfinId, r.TmdbId, Name(keep));
        }

        if (trim)
        {
            if (live)
            {
                var kept = await seerr.KeepSeasonsAsync(r, keep, ct).ConfigureAwait(false);
                if (!kept.SequenceEqual(keep))
                {
                    Log(c, "failed", r, show.Title, "Seerr didn't change the seasons, so it still waits for approval.", true);
                    return;
                }
            }

            Log(c, "trimmed", r, show.Title, $"{Name(r.Seasons)} cut to {Name(keep)}", !live);
        }

        if (approve)
        {
            if (live)
            {
                await seerr.ApproveAsync(r.Id, ct).ConfigureAwait(false);
            }

            Log(c, "approved", r, show.Title, Name(keep) + (why is null ? string.Empty : $" ({why})"), !live);
        }
    }

    /// <summary>Whether the earlier season this person requested is watched far enough, and what that is based on.</summary>
    private (bool Allowed, string? Why, int Earlier, Progress? Progress) Watched(PluginConfiguration c, SeerrRequest r, IReadOnlyList<int> keep, SeerrShow show)
    {
        var first = keep.Where(s => s > 0).DefaultIfEmpty().Min();
        var mine = show.Requests.Where(o => o.Id != r.Id && o.By.Id == r.By.Id && o.Status != RequestStatus.Declined)
            .Select(o => (o.Status, Seasons: o.Status == RequestStatus.Pending ? Kept(c, o.Seasons) : o.Seasons)).ToList();
        var last = mine.SelectMany(o => o.Seasons).Where(s => s > 0 && s < first).DefaultIfEmpty().Max();
        if (last == 0 || r.By.JellyfinId is not { } user || !watch.HasUser(user))
        {
            return (true, null, 0, null);
        }

        var p = watch.Read(watch.Find(r.TmdbId, show.TvdbId, r.JellyfinSeriesId), user, last);
        if (p.Total == 0)
        {
            // It was there and has been removed since, or can't be matched: nobody can say how much of it was watched.
            return (show.Status.TryGetValue(last, out var status) && Seen.Contains(status)) || mine.Any(o => o.Status == RequestStatus.Completed && o.Seasons.Contains(last))
                ? (true, $"season {last} isn't in the library any more", last, null)
                : (false, $"season {last} isn't in the library yet", last, null);
        }

        var why = $"watched {p.Played} of {p.Total} episodes of season {last}" + (p.Furthest > p.Played ? $", up to episode {p.Furthest}" : string.Empty);
        // Jellyfin Enhanced requests the next season shortly before the end, which can be early in a short season.
        var left = other.EpisodesLeft;
        return (Reached(c, Math.Max(p.Played, p.Furthest), p.Total) || (left > 0 && p.Started > 0 && p.Total - p.Played <= left + 1), why, last, p);
    }

    public static bool Reached(PluginConfiguration c, int episodes, int total) => total > 0 && episodes > 0 && episodes * 100 >= Math.Clamp(c.WatchPercent, 1, 100) * total;

    private bool Approves(PluginConfiguration c, SeerrRequest r)
    {
        var had = state.Read(s => s.AutoApprove.GetValueOrDefault(r.By.Id)?.Removed ?? Permissions.None);
        var theirs = (had & (r.Is4k ? Permissions.AutoApprove4k | Permissions.AutoApprove4kTv : Permissions.AutoApprove | Permissions.AutoApproveTv)) != 0;
        return c.Approve switch
        {
            "all" => theirs || !r.Is4k || c.Approve4k,
            "none" => false,
            _ => theirs
        };
    }

    /// <summary>
    /// Seerr marks a request as failed when Sonarr doesn't answer. It's sent again after 1, 2, 4... minutes, for a limited time
    /// counted from when it was first seen: every try changes the request's own date.
    /// </summary>
    private async Task RetryAsync(PluginConfiguration c, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var window = TimeSpan.FromMinutes(Math.Clamp(c.RetryMinutes, 1, 10080));
        foreach (var old in _failed.Where(f => f.Value.First < now - (window * 2)).Select(f => f.Key).ToList())
        {
            _failed.TryRemove(old, out _);
        }

        foreach (var r in await seerr.RequestsAsync("failed", null, ct).ConfigureAwait(false))
        {
            if (LeftAlone(c, r.By))
            {
                continue;
            }

            if (!_failed.TryGetValue(r.Id, out var f))
            {
                if (r.Updated < now - window)
                {
                    continue;
                }

                f = (now, 0, now);
            }

            if (now < f.Next || now > f.First + window)
            {
                continue;
            }

            if (c.Mode != PluginConfiguration.ModeOn)
            {
                Log(c, "retried", r, null, Name(r.Seasons), true);
                continue;
            }

            _failed[r.Id] = (f.First, f.Tries + 1, now.AddMinutes(Math.Min(15, 1 << Math.Min(f.Tries, 4))));
            try
            {
                await seerr.RetryAsync(r.Id, ct).ConfigureAwait(false);
                if (f.Tries == 0)
                {
                    var title = (await seerr.ShowAsync(r.TmdbId, ct).ConfigureAwait(false)).Title;
                    Log(c, "retried", r, title, $"{Name(r.Seasons)}. If it fails again, it's sent again for {window.TotalMinutes:0} minutes.", false);
                }
            }
            catch (SeerrException ex) when (ex.Status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
            {
                // Answered by someone else, or tried again next time.
            }
        }
    }

    public static string Name(IReadOnlyList<int> seasons)
    {
        var parts = new List<string>();
        var real = seasons.Where(s => s > 0).Order().ToList();
        for (var i = 0; i < real.Count; i++)
        {
            var from = real[i];
            while (i + 1 < real.Count && real[i + 1] == real[i] + 1)
            {
                i++;
            }

            parts.Add(from == real[i] ? $"{from}" : $"{from}-{real[i]}");
        }

        var name = real.Count == 0 ? string.Empty : (real.Count == 1 ? "Season " : "Seasons ") + string.Join(", ", parts);
        return !seasons.Contains(0) ? name : name.Length == 0 ? "Specials" : name + " and specials";
    }

    private void Log(PluginConfiguration c, string kind, SeerrRequest r, string? title, string detail, bool once) =>
        state.Log(new LogLine { Kind = kind, Title = title ?? $"Request {r.Id}", User = r.By.Name, Detail = detail, RequestId = r.Id, Preview = c.Mode != PluginConfiguration.ModeOn }, once);
}
