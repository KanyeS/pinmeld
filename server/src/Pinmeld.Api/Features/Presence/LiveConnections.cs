using System.Net;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Hosting;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Presence;

/// <summary>
/// The connections open on one hub that signs in with presence tickets. Each hub has one, so they can all be counted, checked
/// again and closed here without knowing what they're for.
/// </summary>
internal interface ILiveConnections
{
    /// <summary>The feature they're part of: they're closed when it's turned off.</summary>
    Feature Feature { get; }

    int ConnectionCount { get; }

    /// <summary>Every open connection, and the address it came from.</summary>
    IEnumerable<(IPAddress? Address, HubCallerContext Context)> Open();

    /// <summary>Closes the connections of people whose account no longer allows one, and applies what changed in what the others can see.</summary>
    Task RevalidateAsync(CancellationToken ct);
}

/// <summary>The presence hub's connections: rooms people lost access to are left, and new ones joined.</summary>
internal sealed class PresenceConnections(PresenceRegistry registry, IServiceScopeFactory scopes) : ILiveConnections
{
    public Feature Feature => Feature.LiveCursors;

    public int ConnectionCount => registry.ConnectionCount;

    public IEnumerable<(IPAddress? Address, HubCallerContext Context)> Open() => registry.All().Select(c => (c.Address, c.Context));

    public async Task RevalidateAsync(CancellationToken ct)
    {
        var connections = registry.All();
        if (connections.Count == 0)
        {
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        foreach (var byUser in connections.GroupBy(c => c.Peer.UserId))
        {
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == byUser.Key, ct);
            var organizations = user is { IsDisabled: false } ? await PresenceHub.OrganizationsAsync(user, db, ct) : null;
            foreach (var connection in byUser)
            {
                if (organizations is null || !string.Equals(user!.SecurityStamp, connection.SecurityStamp, StringComparison.Ordinal))
                {
                    connection.Context.Abort();
                    continue;
                }

                await registry.SetOrganizationsAsync(connection, organizations);
            }
        }
    }
}
