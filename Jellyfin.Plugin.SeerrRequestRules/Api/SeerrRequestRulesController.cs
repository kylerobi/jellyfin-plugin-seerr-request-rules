using Jellyfin.Plugin.SeerrRequestRules.Configuration;
using Jellyfin.Plugin.SeerrRequestRules.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.SeerrRequestRules.Api;

/// <summary>For the settings page. Administrators only.</summary>
[ApiController]
[Route("SeerrRequestRules")]
[Authorize(Policy = "RequiresElevation")]
public class SeerrRequestRulesController(SeerrClient seerr, SeerrSource source, StateStore state, AutoApprove autoApprove, OtherAutoRequest other, DeclineMail mail, Worker worker) : ControllerBase
{
    [HttpGet("Status")]
    public IActionResult Status()
    {
        var c = Plugin.Instance!.Configuration;
        return Ok(new
        {
            mode = c.Mode,
            ready = seerr.Ready,
            error = worker.LastError,
            lastCheck = worker.LastCheckUtc,
            enhanced = other.Status(),
            email = EmailHubBridge.IsReady ? "ready" : EmailHubBridge.IsInstalled ? "setup" : "missing",
            changed = state.Read(s => s.AutoApprove.Count),
            newPeopleChanged = state.Read(s => s.AutoApproveDefault is not null),
            newPeopleHave = AutoApprove.Split(autoApprove.Default).Remove != 0,
            waiting = state.Read(s => s.Wanted.Count),
            people = autoApprove.Users.OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).Select(u => new
            {
                id = u.Id,
                name = u.Name,
                admin = u.IsAdmin,
                manager = !u.IsAdmin && u.AlwaysApproved,
                autoApprove = AutoApprove.Split(u.Permissions).Remove != 0,
                linked = u.JellyfinId is not null
            })
        });
    }

    /// <summary>What was done, newest first.</summary>
    [HttpGet("Activity")]
    public IActionResult Activity() => Ok(state.Read(s => Enumerable.Reverse(s.Log).ToList()));

    [HttpDelete("Activity")]
    public IActionResult ClearActivity()
    {
        state.Change(s => s.Log.Clear());
        return NoContent();
    }

    [HttpPost("Check")]
    public async Task<IActionResult> Check(CancellationToken ct)
    {
        await worker.RunAsync(true, ct).ConfigureAwait(false);
        return Status();
    }

    /// <summary>Sends the administrator an example of the email about a declined season.</summary>
    [HttpPost("SampleEmail")]
    public Task<IActionResult> SampleEmail(CancellationToken ct) => AnswerAsync(async () =>
    {
        if (!Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var me))
        {
            throw new InvalidOperationException("Sign in as an administrator to get an example.");
        }

        try
        {
            await mail.SampleAsync(Plugin.Instance!.Configuration, me, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (InvalidOperationException or SeerrException or HttpRequestException or OperationCanceledException))
        {
            throw new InvalidOperationException("Email Hub couldn't send it. Its Logs tab says why.");
        }

        return new { ok = true };
    }, ct);

    /// <summary>Other installed plugins that already hold a Seerr address and key (names and addresses only).</summary>
    [HttpGet("Sources")]
    public IActionResult Sources() => Ok(source.Available());

    /// <summary>Checks the address and key typed in (not yet saved).</summary>
    [HttpPost("Test")]
    public async Task<IActionResult> Test([FromBody] TestBody body, CancellationToken ct)
    {
        var typed = new PluginConfiguration
        {
            SeerrUrl = body.SeerrUrl ?? string.Empty,
            SeerrApiKey = body.SeerrApiKey ?? string.Empty,
            SeerrSourcePluginId = body.SeerrSourcePluginId ?? string.Empty
        };
        return await AnswerAsync(async () => new { ok = true, version = await seerr.TestAsync(typed, ct).ConfigureAwait(false) }, ct).ConfigureAwait(false);
    }

    /// <summary>Seerr's own default request limits.</summary>
    [HttpGet("Limits")]
    public Task<IActionResult> Limits(CancellationToken ct) => AnswerAsync(async () =>
    {
        var now = (await seerr.DefaultsAsync(ct).ConfigureAwait(false)).Quotas;
        var before = state.Read(s => s.QuotasBefore);
        return new { ok = true, now, before = before == now ? null : before, beforeText = before is null || before == now ? null : $"Movies: {before.Movie}. Seasons: {before.Tv}." };
    }, ct);

    [HttpPost("Limits")]
    public Task<IActionResult> SetLimits([FromBody] Quotas limits, CancellationToken ct) => AnswerAsync(async () =>
    {
        if (new[] { limits.Movie, limits.Tv }.Any(q => q is null || q.Limit is < 0 or > 10000 || q.Days is < 0 or > 3650))
        {
            throw new InvalidOperationException("A limit can be 0 to 10000, and its days 0 to 3650.");
        }

        var now = (await seerr.DefaultsAsync(ct).ConfigureAwait(false)).Quotas;
        if (now != limits)
        {
            state.Change(s => s.QuotasBefore ??= now);
            await seerr.SetDefaultQuotasAsync(limits, ct).ConfigureAwait(false);
            state.Log(new LogLine { Kind = "settings", Title = "Seerr", Detail = "Default request limits changed." + Change("Movies", now.Movie, limits.Movie) + Change("Seasons", now.Tv, limits.Tv) });
        }

        return new { ok = true };
    }, ct);

    private static string Change(string what, Quota from, Quota to) => from == to ? string.Empty : $" {what}: {to} (was {from}).";

    private async Task<IActionResult> AnswerAsync(Func<Task<object>> work, CancellationToken ct)
    {
        try
        {
            return Ok(await work().ConfigureAwait(false));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or InvalidOperationException or SeerrException or OperationCanceledException)
        {
            return Ok(new { ok = false, error = ex is HttpRequestException ? "Couldn't reach Seerr at that address." : ex is OperationCanceledException ? "Seerr took too long to answer." : ex.Message });
        }
    }
}

public class TestBody
{
    public string? SeerrUrl { get; set; }

    public string? SeerrApiKey { get; set; }

    public string? SeerrSourcePluginId { get; set; }
}
