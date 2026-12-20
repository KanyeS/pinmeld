using System.Net;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Presence;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Authorization;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Docs;

/// <summary>The docs hub's connections: docs people can no longer see are closed, and edit rights follow their role.</summary>
internal sealed class DocsConnections(DocsRegistry registry, IHubContext<DocsHub> hub, IServiceScopeFactory scopes) : ILiveConnections
{
    public Feature Feature => Feature.Docs;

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
        foreach (var connection in connections)
        {
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == connection.Peer.UserId, ct);
            if (user is not { IsDisabled: false } || !string.Equals(user.SecurityStamp, connection.SecurityStamp, StringComparison.Ordinal))
            {
                connection.Context.Abort();
                continue;
            }

            foreach (var (docId, open) in connection.Docs)
            {
                // A doc deleted while it's open isn't closed here (its page says so); losing the organisation or the share is.
                var access = await DocAccess.RoleAsync(db, user.Id, docId, includeDeleted: true, ct);
                if (access is null)
                {
                    connection.Docs.TryRemove(docId, out _);
                    await hub.Groups.RemoveFromGroupAsync(connection.ConnectionId, DocsHub.Group(docId), ct);
                    await hub.Clients.Client(connection.ConnectionId).SendAsync("closed", docId, "You no longer have access to this doc.", ct);
                    await hub.Clients.Group(DocsHub.Group(docId)).SendAsync("peerLeave", docId, connection.Peer.Id, open.ClientId, ct);
                    continue;
                }

                var canEdit = access.Role.Grants(Permission.Comment);
                if (canEdit != open.CanEdit)
                {
                    open.CanEdit = canEdit;
                    await hub.Clients.Client(connection.ConnectionId).SendAsync("access", docId, canEdit, ct);
                }
            }
        }
    }
}
