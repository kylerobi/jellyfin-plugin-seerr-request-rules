using System.Reflection;
using Jellyfin.Plugin.SeerrRequestRules.Configuration;
using Jellyfin.Plugin.SeerrRequestRules.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.SeerrRequestRules.Api;

/// <summary>For client.js: what the signed-in person is told about seasons that were declined. Nobody can ask for someone else's.</summary>
[ApiController]
[Route("SeerrRequestRules")]
[Authorize]
public class DeclinedController(StateStore state, Worker worker) : ControllerBase
{
    private Guid Me => Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var id) ? id : Guid.Empty;

    [HttpGet("client.js")]
    [AllowAnonymous]
    public IActionResult Script() =>
        File(Assembly.GetExecutingAssembly().GetManifestResourceStream("Jellyfin.Plugin.SeerrRequestRules.Web.client.js")!, "text/javascript; charset=utf-8");

    [HttpGet("Declined")]
    public IActionResult Declined()
    {
        var me = Me;
        return Ok(Plugin.Instance!.Configuration is { PopupDeclined: true, Mode: PluginConfiguration.ModeOn } && me != Guid.Empty
            ? state.Read(s => s.Notices.Where(n => n.UserId == me && n.Utc > DateTime.UtcNow.AddDays(-7))
                .Select(n => new { n.Id, n.Before, n.Title, n.After, More = n.More.ToList() }).ToList())
            : []);
    }

    /// <summary>The same right after they requested something: looks at Seerr first, instead of when it's time to.</summary>
    [HttpPost("Declined")]
    public async Task<IActionResult> AfterRequest(CancellationToken ct)
    {
        if (Plugin.Instance!.Configuration is { PopupDeclined: true, WatchedRule: true, Mode: PluginConfiguration.ModeOn })
        {
            try
            {
                await worker.RunSoonAsync().WaitAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // It shows the next time they are here.
            }
        }

        return Declined();
    }

    [HttpPost("Declined/Seen")]
    public IActionResult Seen([FromBody] List<string> ids)
    {
        var me = Me;
        if (state.Read(s => s.Notices.Exists(n => n.UserId == me && ids.Contains(n.Id))))
        {
            state.Change(s => s.Notices.RemoveAll(n => n.UserId == me && ids.Contains(n.Id)));
        }

        return NoContent();
    }
}
