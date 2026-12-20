using Pinmeld.Api.Hosting;
using Pinmeld.Api.Network;
using Pinmeld.Domain.Network;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Features.Presence;

/// <summary>
/// Live connections (presence and docs) stay open for hours, so they are checked again while open:
/// <list type="bullet">
/// <item>every few minutes, against the user's account (disabled, or signed out everywhere: closed) and organisations
/// (presence rooms they lost access to are left, new ones joined; docs they can no longer see are closed, and edit
/// rights follow their role);</item>
/// <item>straight away when an administrator changes the network allow list (connections from outside it are closed).</item>
/// </list>
/// </summary>
internal sealed partial class PresenceRevalidator(
    IEnumerable<ILiveConnections> hubs,
    NetworkAccess network,
    FeatureSwitches features,
    IOptions<PresenceOptions> options,
    TimeProvider clock,
    ILogger<PresenceRevalidator> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        network.Changed += CloseOutsideNetwork;
        features.Changed += CloseTurnedOff;
        try
        {
            using var timer = new PeriodicTimer(options.Value.RevalidateEvery, clock);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await RevalidateAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogRevalidationFailed(logger, ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            network.Changed -= CloseOutsideNetwork;
            features.Changed -= CloseTurnedOff;
        }
    }

    public async Task RevalidateAsync(CancellationToken ct)
    {
        foreach (var hub in hubs)
        {
            await hub.RevalidateAsync(ct);
        }
    }

    /// <summary>A feature was turned off: close its live connections now (they can't reconnect while it's off).</summary>
    private void CloseTurnedOff(IReadOnlyDictionary<Feature, bool> changed)
    {
        foreach (var (_, context) in hubs.Where(h => changed.TryGetValue(h.Feature, out var on) && !on).SelectMany(h => h.Open()))
        {
            context.Abort();
        }
    }

    private void CloseOutsideNetwork(IpAllowList list)
    {
        foreach (var (address, context) in hubs.SelectMany(h => h.Open()))
        {
            if (!network.KeepsOpen(list, address))
            {
                context.Abort();
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Checking presence connections failed")]
    private static partial void LogRevalidationFailed(ILogger logger, Exception exception);
}
