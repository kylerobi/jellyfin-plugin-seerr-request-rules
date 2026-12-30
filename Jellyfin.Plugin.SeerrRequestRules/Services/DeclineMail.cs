using System.Net;
using System.Net.Mail;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.SeerrRequestRules.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SeerrRequestRules.Services;

/// <summary>A later season that was declined because the earlier one isn't watched yet.</summary>
/// <param name="What">The declined seasons, such as "Season 2".</param>
/// <param name="Earlier">The season to watch first.</param>
/// <param name="Progress">How far they are in it, or null when it isn't in the library yet.</param>
/// <param name="ThenRequested">Whether the plugin requests the declined season by itself once enough is watched.</param>
public record Declined(SeerrUser By, int TmdbId, string Title, string What, int Earlier, Progress? Progress, bool ThenRequested);

/// <summary>
/// Tells people by email and in a popup why a season was declined and what to do. Email Hub sends the email, with its mail server and look; client.js shows the popup.
/// Nothing here may hold up or stop the rules, and addresses are never stored or logged.
/// </summary>
public class DeclineMail(SeerrClient seerr, StateStore state, IApplicationPaths paths, IServerApplicationHost host, ILogger<DeclineMail> logger)
{
    /// <summary>One email per person, however many of their requests were declined in this round.</summary>
    public void Send(PluginConfiguration c, IReadOnlyList<Declined> declined)
    {
        if (c.PopupDeclined && declined.Count > 0)
        {
            var popups = declined.Select(d => Message(c.WatchPercent, d)).ToList();
            state.Change(s =>
            {
                // Only the newest about the same season.
                s.Notices.RemoveAll(o => o.Utc < DateTime.UtcNow.AddDays(-7) || popups.Any(n => n.UserId == o.UserId && n.About == o.About));
                s.Notices.AddRange(popups);
            });
        }

        if (!c.EmailDeclined || declined.Count == 0)
        {
            return;
        }

        var people = declined.GroupBy(d => d.By.Id).Select(g => g.ToList()).ToList();
        var percent = c.WatchPercent;
        _ = Task.Run(async () =>
        {
            foreach (var mine in people)
            {
                var line = new LogLine { Title = string.Join(", ", mine.Select(d => d.Title).Distinct()), User = mine[0].By.Name };
                try
                {
                    await SendAsync(percent, mine).ConfigureAwait(false);
                    line.Kind = "emailed";
                    line.Detail = "Told why it was declined.";
                }
                catch (Exception ex)
                {
                    line.Kind = "failed";
                    line.Detail = "The email wasn't sent. " + (ex is InvalidOperationException or SeerrException ? ex.Message : "Email Hub's Logs tab may say more.");
                    logger.LogWarning("An email about a declined season wasn't sent ({Type})", ex.GetType().Name);
                }

                state.Log(line);
            }
        });
    }

    /// <summary>An example to the administrator who asks for one.</summary>
    public async Task SampleAsync(PluginConfiguration c, Guid user, CancellationToken ct)
    {
        Ready();
        var to = Address(user) ?? (await seerr.UsersAsync(ct).ConfigureAwait(false)).FirstOrDefault(u => u.JellyfinId == user) switch
        {
            { } me => await seerr.EmailAsync(me.Id, ct).ConfigureAwait(false),
            _ => null
        };
        if (!LooksLikeEmail(to))
        {
            throw new InvalidOperationException("No email address was found for your account in Password Reset, Account Requests or Seerr.");
        }

        var by = new SeerrUser(0, string.Empty, Permissions.None, user, default);
        var (subject, html) = Write(c.WatchPercent, [new Declined(by, 0, "Example Show", "Season 2", 1, new Progress(10, 2, 2, 2, 2), c.AutoRequest)]);
        await EmailHubBridge.SendAsync(to!.Trim(), subject, html, host.FriendlyName, ct).ConfigureAwait(false);
    }

    /// <summary>The subject and message. Titles come from outside, so everything is encoded.</summary>
    public static (string Subject, string Html) Write(int percent, IReadOnlyList<Declined> declined)
    {
        var html = declined.Count == 1
            ? $"<p>{Text(declined[0], percent)}</p>"
            : "<p>Some of your requests were declined for now:</p>" + string.Concat(declined.Select(d => $"<p>{Text(d, percent)}</p>"));
        var one = declined[0];
        var subject = declined.Count == 1 ? $"{one.Title}: {char.ToLowerInvariant(one.What[0])}{one.What[1..]} was declined for now" : "Some of your requests were declined for now";
        return (new string(subject.Where(ch => !char.IsControl(ch)).ToArray()), html);
    }

    /// <summary>What to tell someone, as plain text. The email and the popup say the same.</summary>
    public static Notice Message(int percent, Declined d)
    {
        percent = Math.Clamp(percent, 1, 100);
        var what = $"{char.ToLowerInvariant(d.What[0])}{d.What[1..]}";
        var message = new Notice
        {
            UserId = d.By.JellyfinId ?? Guid.Empty,
            About = Notice.For(d.TmdbId, d.What),
            Before = $"Your request for {what} of ",
            Title = d.Title,
            After = $" was declined for now, because you haven't watched enough of season {d.Earlier} yet."
        };
        message.More.Add(d.Progress is { Total: > 0 } p
            ? $"Watch at least {percent}% of season {d.Earlier} first. That's {((p.Total * percent) + 99) / 100} of its {p.Total} episodes, and you've watched {p.Played} so far."
            : $"Season {d.Earlier} isn't here yet. Once it is, watch at least {percent}% of it first.");
        message.More.Add(d.ThenRequested
            ? $"Once you've watched enough, {what} will be requested on your behalf. You don't have to request it again."
            : $"Then you can request {what} again.");
        return message;
    }

    private static string Text(Declined d, int percent)
    {
        var m = Message(percent, d);
        return WebUtility.HtmlEncode(m.Before) + $"<b>{WebUtility.HtmlEncode(m.Title)}</b>" + WebUtility.HtmlEncode(m.After)
            + string.Concat(m.More.Select(l => "<br><br>" + WebUtility.HtmlEncode(l)));
    }

    private static void Ready()
    {
        if (!EmailHubBridge.IsReady)
        {
            throw new InvalidOperationException(EmailHubBridge.IsInstalled ? "Email Hub's mail server isn't set up yet." : "Email Hub isn't installed or needs a restart.");
        }
    }

    private async Task SendAsync(int percent, IReadOnlyList<Declined> mine)
    {
        Ready();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var by = mine[0].By;
        var to = (by.JellyfinId is { } id ? Address(id) : null) ?? await seerr.EmailAsync(by.Id, limit.Token).ConfigureAwait(false);
        if (!LooksLikeEmail(to))
        {
            // Seerr uses the user name as the address of people it imported from Jellyfin.
            throw new InvalidOperationException("They have no email address in Password Reset, Account Requests or Seerr.");
        }

        var (subject, html) = Write(percent, mine);
        await EmailHubBridge.SendAsync(to!.Trim(), subject, html, host.FriendlyName, limit.Token).ConfigureAwait(false);
    }

    /// <summary>The address they confirmed for Password Reset, or gave Account Requests. The same order as Email Hub's. Only reads those files.</summary>
    private string? Address(Guid user) =>
        Find("PasswordReset", "users.json", r => Same(r["UserId"], user))
        ?? Find("AccountRequests", "requests.json", r => r["Status"]?.ToString() == "Approved" && Same(r["JellyfinUserId"], user));

    private static bool Same(JsonNode? id, Guid user) => Guid.TryParse(id?.ToString(), out var g) && g == user;

    private string? Find(string folder, string file, Func<JsonObject, bool> match)
    {
        try
        {
            var path = Path.Combine(paths.PluginConfigurationsPath, folder, file);
            return !File.Exists(path) ? null : (JsonNode.Parse(File.ReadAllText(path)) as JsonArray)?.OfType<JsonObject>()
                .Where(match).Select(r => r["Email"]?.ToString()).FirstOrDefault(LooksLikeEmail);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            logger.LogWarning("Couldn't read {Folder}/{File} ({Type})", folder, file, ex.GetType().Name);
            return null;
        }
    }

    private static bool LooksLikeEmail(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        var at = text.LastIndexOf('@');
        return at > 0 && text.Length <= 254 && text.IndexOf('.', at) >= at + 2 && !text.EndsWith('.')
            && MailAddress.TryCreate(text, out var parsed) && parsed.Address == text;
    }
}
