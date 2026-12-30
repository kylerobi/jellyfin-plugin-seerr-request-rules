using Jellyfin.Plugin.SeerrRequestRules.Configuration;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SeerrRequestRules.Services;

/// <summary>Does the work every few seconds, one run at a time, and at once after a settings change or when someone stops an episode.</summary>
public class Worker(SeerrClient seerr, RequestRules rules, AutoApprove autoApprove, NextSeason nextSeason, OtherAutoRequest other, IUserDataManager userData, ILogger<Worker> logger)
    : BackgroundService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private volatile bool _settingsChanged = true;
    private volatile bool _uninstalling;
    private readonly Lock _soonLock = new();
    private Task? _soon;

    public static Worker? Current { get; private set; }

    public string? LastError { get; private set; }

    public DateTime? LastCheckUtc { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Current = this;
        Plugin.Instance!.ConfigurationChanged += (_, _) =>
        {
            _settingsChanged = true;
            Wake();
        };
        userData.UserDataSaved += OnUserDataSaved;
        try
        {
            // Let Jellyfin finish starting first.
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken).ConfigureAwait(false);
            while (true)
            {
                await RunAsync(false, stoppingToken).ConfigureAwait(false);
                await _wake.WaitAsync(TimeSpan.FromSeconds(Math.Clamp(Plugin.Instance.Configuration.CheckSeconds, 10, 3600)), stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            userData.UserDataSaved -= OnUserDataSaved;
        }
    }

    /// <summary>
    /// A run that starts after this call, for someone who just requested something. However many people ask at once, at most one
    /// run waits behind the current one. It isn't tied to the person's own connection, which could end in the middle of it.
    /// </summary>
    public Task RunSoonAsync()
    {
        lock (_soonLock)
        {
            return _soon ??= Task.Run(async () =>
            {
                await _gate.WaitAsync().ConfigureAwait(false);
                lock (_soonLock)
                {
                    _soon = null;
                }

                await RunHeldAsync(false, CancellationToken.None).ConfigureAwait(false);
            });
        }
    }

    /// <summary>One run. With <paramref name="everything"/>, people's permissions in Seerr too, which are otherwise looked at every 10 minutes.</summary>
    public async Task RunAsync(bool everything, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        await RunHeldAsync(everything, ct).ConfigureAwait(false);
    }

    /// <summary>The run itself, once it's this one's turn. Lets the next one go when it's done.</summary>
    private async Task RunHeldAsync(bool everything, CancellationToken ct)
    {
        try
        {
            if (_uninstalling)
            {
                return;
            }

            var c = Plugin.Instance!.Configuration;
            var ready = seerr.Ready;
            other.Apply(c, ready);
            if (!ready)
            {
                LastError = null;
                return;
            }

            if (everything || _settingsChanged || autoApprove.UsersRead < DateTimeOffset.UtcNow.AddMinutes(-10))
            {
                _settingsChanged = false;
                try
                {
                    await autoApprove.ApplyAsync(c, ct).ConfigureAwait(false);
                }
                catch
                {
                    _settingsChanged = true;
                    throw;
                }
            }

            if (c.Mode != PluginConfiguration.ModeOff)
            {
                await nextSeason.RunAsync(c, ct).ConfigureAwait(false);
                await rules.RunAsync(c, ct).ConfigureAwait(false);
            }

            if (LastError is not null)
            {
                logger.LogInformation("Seerr answers again.");
            }

            LastError = null;
            LastCheckUtc = DateTime.UtcNow;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Anything that got past here would end the timer, and .NET then shuts the whole server down.
            var problem = ex switch
            {
                HttpRequestException => "Couldn't reach Seerr.",
                OperationCanceledException => "Seerr took too long to answer.",
                _ => ex.Message
            };
            if (problem != LastError)
            {
                // Once, not at every run while it lasts.
                logger.LogWarning("Seerr's requests weren't checked: {Problem} ({Type})", problem, ex.GetType().Name);
            }

            LastError = problem;
            LastCheckUtc = DateTime.UtcNow;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Gives Seerr and Jellyfin Enhanced their own settings back.</summary>
    public void PutEverythingBack(TimeSpan atMost)
    {
        _uninstalling = true;
        using var limit = new CancellationTokenSource(atMost);
        try
        {
            Task.Run(
                async () =>
                {
                    await _gate.WaitAsync(limit.Token).ConfigureAwait(false);
                    try
                    {
                        var off = new PluginConfiguration { Mode = PluginConfiguration.ModeOff };
                        other.Apply(off, true);
                        if (seerr.Ready)
                        {
                            await autoApprove.ApplyAsync(off, limit.Token).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        _gate.Release();
                    }
                },
                limit.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            logger.LogError("Seerr's auto-approve settings couldn't be put back: {Message}", ex.Message);
        }
    }

    private void OnUserDataSaved(object? sender, UserDataSaveEventArgs e)
    {
        if (nextSeason.Notice(e))
        {
            Wake();
        }
    }

    private void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
        }
    }
}
