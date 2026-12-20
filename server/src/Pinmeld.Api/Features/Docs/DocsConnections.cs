using System.Net;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Presence;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Authorization;
using Pinmeld.Infrastructure.Persistence;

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
        var userIds = connections.Select(c => c.Peer.UserId).Distinct().ToList();
        var stamps = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id) && !u.IsDisabled).ToDictionaryAsync(u => u.Id, u => u.SecurityStamp, ct);
        foreach (var byUser in connections.GroupBy(c => c.Peer.UserId))
        {
            var allowed = byUser.Where(c => stamps.TryGetValue(byUser.Key, out var stamp) && string.Equals(stamp, c.SecurityStamp, StringComparison.Ordinal)).ToList();
            foreach (var connection in byUser.Except(allowed))
            {
                connection.Context.Abort();
            }

            // One look at what they may open now, for all their tabs.
            // A doc deleted while it's open isn't closed here (its page says so); losing the organisation or the share is.
            var open = allowed.SelectMany(c => c.Docs.Select(d => (Connection: c, DocId: d.Key, Doc: d.Value))).ToList();
            var roles = await DocAccess.RolesAsync(db, byUser.Key, [.. open.Select(o => o.DocId).Distinct()], includeDeleted: true, ct);
            await ApplyAsync(open, roles, ct);
        }
    }

    /// <summary>Closes the open docs that aren't among <paramref name="roles"/>, and tells tabs whose right to edit has changed.</summary>
    private async Task ApplyAsync(
        IEnumerable<(DocsConnection Connection, Guid DocId, OpenDoc Doc)> open, Dictionary<Guid, DocRole> roles, CancellationToken ct)
    {
        foreach (var (connection, docId, doc) in open)
        {
            if (!roles.TryGetValue(docId, out var access))
            {
                connection.Docs.TryRemove(docId, out _);
                await hub.Groups.RemoveFromGroupAsync(connection.ConnectionId, DocsHub.Group(docId), ct);
                await hub.Clients.Client(connection.ConnectionId).SendAsync("closed", docId, "You no longer have access to this doc.", ct);
                await hub.Clients.Group(DocsHub.Group(docId)).SendAsync("peerLeave", docId, connection.Peer.Id, doc.ClientId, ct);
                continue;
            }

            var canEdit = access.Role.Grants(Permission.Comment);
            if (canEdit != doc.CanEdit)
            {
                doc.CanEdit = canEdit;
                await hub.Clients.Client(connection.ConnectionId).SendAsync("access", docId, canEdit, ct);
            }
        }
    }
}
