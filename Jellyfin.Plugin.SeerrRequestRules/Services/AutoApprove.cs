using Jellyfin.Plugin.SeerrRequestRules.Configuration;

namespace Jellyfin.Plugin.SeerrRequestRules.Services;

/// <summary>
/// Seerr can't change a request once it's approved, so people with auto-approve for shows would get past the rules. While
/// the rules are on, this takes only that permission away (movies stay as they are) and remembers it, to put it back afterwards.
/// </summary>
public class AutoApprove(SeerrClient seerr, StateStore state)
{
    private const Permissions Tv = Permissions.AutoApprove | Permissions.AutoApproveTv;
    private const Permissions Tv4k = Permissions.AutoApprove4k | Permissions.AutoApprove4kTv;

    /// <summary>Everyone in Seerr, as of the last look.</summary>
    public IReadOnlyList<SeerrUser> Users { get; private set; } = [];

    public DateTimeOffset UsersRead { get; private set; }

    /// <summary>Permissions new people get, as of the last look.</summary>
    public Permissions Default { get; private set; }

    public static bool Wants(PluginConfiguration c) => c.ManageAutoApprove && (c.TrimSeasons || c.WatchedRule);

    /// <summary>What to take away and what to give instead: "auto-approve everything" becomes "auto-approve movies".</summary>
    public static (Permissions Remove, Permissions Add) Split(Permissions p)
    {
        if ((p & (Permissions.Admin | Permissions.ManageRequests)) != 0)
        {
            return default;
        }

        var add = (p.HasFlag(Permissions.AutoApprove) ? Permissions.AutoApproveMovie : 0) | (p.HasFlag(Permissions.AutoApprove4k) ? Permissions.AutoApprove4kMovie : 0);
        return (p & (Tv | Tv4k), add & ~p);
    }

    public async Task ReadUsersAsync(CancellationToken ct)
    {
        Users = await seerr.UsersAsync(ct).ConfigureAwait(false);
        UsersRead = DateTimeOffset.UtcNow;
    }

    public async Task ApplyAsync(PluginConfiguration c, CancellationToken ct)
    {
        await ReadUsersAsync(ct).ConfigureAwait(false);
        Default = (await seerr.DefaultsAsync(ct).ConfigureAwait(false)).Permissions;
        var on = c.Mode == PluginConfiguration.ModeOn && Wants(c);
        await ApplyDefaultAsync(on, ct).ConfigureAwait(false);

        var changed = new List<string>();
        var back = new List<string>();
        foreach (var u in Users)
        {
            var known = state.Read(s => s.AutoApprove.GetValueOrDefault(u.Id));
            if (known is not null && known.JellyfinId != u.JellyfinId)
            {
                // Another Seerr, or an id that now belongs to someone else.
                state.Change(s => s.AutoApprove.Remove(u.Id));
                known = null;
            }

            if (on && !RequestRules.LeftAlone(c, u))
            {
                var (remove, add) = Split(u.Permissions);
                if (remove != 0)
                {
                    // Written down first, so it can be put back whatever happens next.
                    state.Change(s => s.AutoApprove[u.Id] = new Taken { Removed = (known?.Removed ?? 0) | remove, Added = (known?.Added ?? 0) | add, JellyfinId = u.JellyfinId });
                    await seerr.SetPermissionsAsync(u.Id, (u.Permissions & ~remove) | add, ct).ConfigureAwait(false);
                    changed.Add(u.Name);
                }
                else if (known is null && state.Read(s => s.AutoApproveDefault) is { } d && d.Removed != 0 && u.Created >= d.Utc.AddSeconds(-1) && u.Permissions == Default) // Seerr leaves fractions of a second out
                {
                    // Joined since then, and would have had it from the start.
                    state.Change(s => s.AutoApprove[u.Id] = new Taken { Removed = d.Removed, Added = d.Added, JellyfinId = u.JellyfinId });
                }
            }
            else if (known is not null)
            {
                if (!u.AlwaysApproved && (u.Permissions & known.Removed) == 0)
                {
                    await seerr.SetPermissionsAsync(u.Id, (u.Permissions & ~known.Added) | known.Removed, ct).ConfigureAwait(false);
                    back.Add(u.Name);
                }

                state.Change(s => s.AutoApprove.Remove(u.Id));
            }
        }

        Report(changed, "Auto-approve for shows taken away, so the rules can work.");
        Report(back, "Auto-approve for shows given back.");
    }

    private async Task ApplyDefaultAsync(bool on, CancellationToken ct)
    {
        var known = state.Read(s => s.AutoApproveDefault);
        if (on)
        {
            var (remove, add) = Split(Default);
            if (remove != 0)
            {
                state.Change(s => s.AutoApproveDefault = new Taken { Removed = (known?.Removed ?? 0) | remove, Added = (known?.Added ?? 0) | add, Utc = known?.Utc ?? DateTimeOffset.UtcNow });
                Default = (Default & ~remove) | add;
                await seerr.SetDefaultPermissionsAsync(Default, ct).ConfigureAwait(false);
                Report(["New people"], "Auto-approve for shows taken away, so the rules can work.");
            }
        }
        else if (known is not null)
        {
            if ((Default & (known.Removed | Permissions.Admin | Permissions.ManageRequests)) == 0)
            {
                Default = (Default & ~known.Added) | known.Removed;
                await seerr.SetDefaultPermissionsAsync(Default, ct).ConfigureAwait(false);
                Report(["New people"], "Auto-approve for shows given back.");
            }

            state.Change(s => s.AutoApproveDefault = null);
        }
    }

    private void Report(List<string> names, string what)
    {
        foreach (var name in names)
        {
            state.Log(new LogLine { Kind = "settings", Title = "Seerr", User = name, Detail = what });
        }
    }
}
