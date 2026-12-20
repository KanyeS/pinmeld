using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Features.Presence;
using Pinmeld.Api.Hosting;
using Pinmeld.Api.Network;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Docs;

public sealed record DocUpdateMessage(long Seq, byte[] Bytes);

/// <summary>Everything a client needs to start editing: the last snapshot, the updates since, and who else is here.</summary>
/// <param name="State">The Yjs state as of <paramref name="SnapshotSeq"/>, or null for a new doc.</param>
/// <param name="Content">The markdown as of the snapshot; used to start a doc that has text but no Yjs state yet.</param>
/// <param name="Me">How others see this connection.</param>
public sealed record DocOpenResponse(
    Guid DocId, byte[]? State, string Content, long SnapshotSeq, IReadOnlyList<DocUpdateMessage> Updates, bool CanEdit, PresencePeer Me, IReadOnlyList<PresencePeer> Peers,
    string Kind = DocKinds.Doc);

/// <summary>One doc open on a connection.</summary>
internal sealed class OpenDoc(Guid organizationId, bool canEdit, long clientId)
{
    public Guid OrganizationId { get; } = organizationId;

    public bool CanEdit { get; set; } = canEdit;

    /// <summary>The Yjs client id of the connection's copy of the doc, so its caret can be removed when it leaves.</summary>
    public long ClientId { get; } = clientId;
}

/// <summary>One open docs connection (one browser tab).</summary>
internal sealed class DocsConnection(string connectionId, HubCallerContext context, PresencePeer peer, string securityStamp, IPAddress? address)
{
    public string ConnectionId { get; } = connectionId;

    public HubCallerContext Context { get; } = context;

    public PresencePeer Peer { get; } = peer;

    public string SecurityStamp { get; } = securityStamp;

    public IPAddress? Address { get; } = address;

    public ConcurrentDictionary<Guid, OpenDoc> Docs { get; } = new();

    /// <summary>On a demo server, whether the demo's limits apply to this person (everyone but instance administrators).</summary>
    public bool DemoLimited { get; init; }
}

/// <summary>Who has which doc open, in memory. The docs themselves are never held here.</summary>
internal sealed class DocsRegistry(IOptions<PresenceOptions> options)
{
    private readonly ConcurrentDictionary<string, DocsConnection> _connections = new(StringComparer.Ordinal);

    public bool TryAdd(DocsConnection connection)
    {
        // Each tab is a connection; allow a few more than for presence.
        if (_connections.Values.Count(c => c.Peer.UserId == connection.Peer.UserId) >= options.Value.MaxConnectionsPerUser * 2)
        {
            return false;
        }

        _connections[connection.ConnectionId] = connection;
        return true;
    }

    public int ConnectionCount => _connections.Count;

    public DocsConnection? Get(string connectionId) => _connections.GetValueOrDefault(connectionId);

    public DocsConnection? Remove(string connectionId) => _connections.TryRemove(connectionId, out var connection) ? connection : null;

    public List<DocsConnection> All() => [.. _connections.Values];

    /// <summary>The other connections with this doc open.</summary>
    public List<DocsConnection> PeersOf(Guid docId, string exceptConnectionId) =>
        [.. _connections.Values.Where(c => c.ConnectionId != exceptConnectionId && c.Docs.ContainsKey(docId))];
}

/// <summary>
/// Live co-editing of docs. The server never interprets the Yjs documents: it stores and relays bytes.
/// <list type="bullet">
/// <item><c>Open</c>: the last snapshot plus the updates since; joins the doc's group.</item>
/// <item><c>Update</c>: an edit (Commenters and above). Given the next number for the doc and sent to everyone else straight
/// away; saved with the next batch (see <see cref="DocEditBuffer"/>).</item>
/// <item><c>Awareness</c>: carets, selections and pointers. Only relayed.</item>
/// <item><c>Snapshot</c>: an editor's merged copy plus its markdown, replacing the updates it includes. It's accepted only if
/// it's at least as new as the stored one, so two editors snapshotting at once can't lose edits.</item>
/// </list>
/// Server → client: <c>update(docId, seq, bytes)</c>, <c>awareness(docId, bytes)</c>, <c>peerJoin(docId, peer)</c>,
/// <c>peerLeave(docId, peerId, clientId)</c>, <c>compact(docId)</c>, <c>access(docId, canEdit)</c>, <c>closed(docId, reason)</c>.
/// </summary>
[Authorize(AuthenticationSchemes = PresenceTicketHandler.SchemeName)]
internal sealed partial class DocsHub(
    DocsRegistry registry, PinmeldDbContext db, DocSnapshots snapshots, DocEditBuffer edits, IOptions<PresenceOptions> options, TimeProvider clock,
    FeatureSwitches features, Notifications.NotificationService notifications, Demo.DemoDocGuard demo, DocActivity activity,
    NetworkAccess network) : Hub
{
    /// <summary>Ask an editor for a snapshot once this many updates are waiting, and again every <see cref="CompactEvery"/> after.</summary>
    public const int CompactAfter = 100;
    public const int CompactEvery = 50;
    public const int MaxUpdateBytes = 256 * 1024;
    public const int MaxStateBytes = 2 * 1024 * 1024;

    public static string Group(Guid docId) => $"doc:{docId:N}";

    public override async Task OnConnectedAsync()
    {
        if (await LiveIdentity.LoadAsync(Context, db, Context.ConnectionAborted) is not { } user)
        {
            Context.Abort();
            return;
        }

        LiveIdentity.AttachBucket(Context, options.Value, clock);
        var connection = new DocsConnection(Context.ConnectionId, Context, LiveIdentity.PeerFor(user), user.SecurityStamp, Context.GetHttpContext()?.Connection.RemoteIpAddress)
        {
            DemoLimited = !user.IsSystemAdmin,
        };
        if (!registry.TryAdd(connection) || !await LiveIdentity.StillAllowedAsync(Context, Feature.Docs, features, network))
        {
            Context.Abort();
        }
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (registry.Remove(Context.ConnectionId) is { } connection)
        {
            foreach (var (docId, open) in connection.Docs)
            {
                await Clients.Group(Group(docId)).SendAsync("peerLeave", docId, connection.Peer.Id, open.ClientId);
            }
        }
    }

    /// <param name="clientId">The Yjs client id of this tab's copy of the doc.</param>
    public async Task<DocOpenResponse> Open(Guid docId, long clientId)
    {
        var me = Me();
        // Through its own organisation or one it's shared with: either way it's the same doc, so everyone edits one copy.
        var access = await Pinmeld.Api.Access.DocAccess.RoleAsync(db, me.Peer.UserId, docId, includeDeleted: false, Context.ConnectionAborted);
        if (access is null)
        {
            throw new HubException("This doc doesn't exist or you can't see it.");
        }

        var kind = await db.Docs.AsNoTracking().Where(d => d.Id == docId).Select(d => d.Kind).SingleAsync(Context.ConnectionAborted);
        if (kind == DocKinds.Board && !await features.IsEnabledAsync(Feature.Boards, Context.ConnectionAborted))
        {
            throw new HubException("Boards are turned off on this server.");
        }

        if (kind == DocKinds.Kanban && !await features.IsEnabledAsync(Feature.Kanban, Context.ConnectionAborted))
        {
            throw new HubException("Kanban boards are turned off on this server.");
        }

        if (DocKinds.HasNoText(kind))
        {
            throw new HubException(kind == DocKinds.SiteMap
                ? "A site map has nothing to edit here: run it again from the extension instead."
                : "A hosted site has nothing to edit here: upload a new version instead.");
        }

        // Join first, so no update made while this one loads is missed; seeing one twice does no harm.
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(docId));
        var canEdit = access.Role.Grants(Permission.Comment);
        me.Docs[docId] = new OpenDoc(access.OrganizationId, canEdit, clientId);

        // Edits still waiting to be saved are written first, so they're among the updates read below.
        await edits.FlushAsync(Context.ConnectionAborted);

        // One read transaction, so the snapshot and the updates after it match.
        await using var tx = await db.Database.BeginTransactionAsync();
        var doc = await db.Docs.AsNoTracking().Where(d => d.Id == docId).Select(d => new { d.State, d.Content, d.SnapshotSeq }).SingleAsync();
        var updates = await db.DocUpdates.AsNoTracking().Where(u => u.DocId == docId && u.Seq > doc.SnapshotSeq).OrderBy(u => u.Seq)
            .Select(u => new DocUpdateMessage(u.Seq, u.Bytes)).ToListAsync();
        await tx.CommitAsync();

        await Clients.OthersInGroup(Group(docId)).SendAsync("peerJoin", docId, me.Peer);
        var peers = registry.PeersOf(docId, Context.ConnectionId).Select(c => c.Peer).ToList();
        return new DocOpenResponse(docId, doc.State, doc.Content, doc.SnapshotSeq, updates, canEdit, me.Peer, peers, kind);
    }

    public async Task Close(Guid docId)
    {
        var me = Me();
        if (me.Docs.TryRemove(docId, out var open))
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, Group(docId));
            await Clients.Group(Group(docId)).SendAsync("peerLeave", docId, me.Peer.Id, open.ClientId);
        }
    }

    /// <summary>Numbers an edit, sends it to everyone else on the doc and queues it to be saved. Returns its number.</summary>
    public async Task<long> Update(Guid docId, byte[] update)
    {
        var me = Me();
        Editing(me, docId);
        if (update.Length is 0 or > MaxUpdateBytes)
        {
            throw new HubException("That edit is too large.");
        }

        await DemoCheckAsync(() => demo.CheckUpdateAsync(docId, LimitedUser(me), update, () => StoredForDemoAsync(docId)));
        var (seq, snapshotSeq) = await edits.AppendAsync(docId, me.Peer.UserId, update, Context.ConnectionAborted);
        await Clients.OthersInGroup(Group(docId)).SendAsync("update", docId, seq, update);
        await CountEditAsync(docId, me.Peer.UserId);
        var waiting = seq - snapshotSeq;
        if (waiting >= CompactAfter && (waiting - CompactAfter) % CompactEvery == 0)
        {
            await Clients.Caller.SendAsync("compact", docId);
        }

        return seq;
    }

    /// <summary>Relays carets, selections and pointers (Yjs awareness) to everyone else on the doc, unless live cursors are off.</summary>
    public async Task Awareness(Guid docId, byte[] update)
    {
        var me = Me();
        if (me.Docs.ContainsKey(docId) && await features.IsEnabledAsync(Feature.LiveCursors, Context.ConnectionAborted))
        {
            await Clients.OthersInGroup(Group(docId)).SendAsync("awareness", docId, update);
        }
    }

    /// <summary>
    /// Replaces the updates up to <paramref name="upToSeq"/> with the editor's merged state, and saves the markdown for search,
    /// links and history. Returns false if a newer snapshot is already stored.
    /// </summary>
    public async Task<bool> Snapshot(Guid docId, byte[] state, string markdown, long upToSeq)
    {
        var me = Me();
        Editing(me, docId);
        if (state.Length > MaxStateBytes || markdown.Length > Doc.MaxContentLength)
        {
            throw new HubException("This doc is too large to save. Split it into smaller docs.");
        }

        await DemoCheckAsync(() => demo.CheckSnapshotAsync(docId, LimitedUser(me), state, markdown, () => StoredForDemoAsync(docId)));

        // The edits it includes may still be waiting to be saved.
        await edits.FlushAsync(Context.ConnectionAborted);
        SavedSnapshot? saved = null;
        await DemoCheckAsync(async () =>
            saved = await snapshots.SaveAsync(docId, state, markdown, upToSeq, me.Peer.UserId, default));
        if (saved is null)
        {
            return false;
        }

        edits.SnapshotSaved(docId, upToSeq);
        if (!string.Equals(saved.OldContent, markdown, StringComparison.Ordinal))
        {
            await notifications.DocEditedAsync(saved.Doc, saved.OldContent, saved.LastEditor, Context.ConnectionAborted);
        }

        if (saved.Afterwards is { } afterwards)
        {
            await afterwards(saved.LastEditor, Context.ConnectionAborted);
        }

        return true;
    }

    /// <summary>The caller's id if the demo's limits apply to them (see <see cref="Demo.DemoCaller"/>); null otherwise.</summary>
    private static Guid? LimitedUser(DocsConnection me) => me.DemoLimited ? me.Peer.UserId : null;

    /// <summary>Runs a demo check or a save; a refusal goes back to the editor as a hub error with its reason.</summary>
    private static async Task DemoCheckAsync(Func<Task> check)
    {
        try
        {
            await check();
        }
        catch (Demo.DemoRefusedException refused)
        {
            throw new HubException(refused.Message.StartsWith(Demo.DemoDocGuard.RefusalPrefix, StringComparison.Ordinal)
                ? refused.Message
                : Demo.DemoDocGuard.RefusalPrefix + refused.Message);
        }
    }

    /// <summary>What's stored for a doc, with every numbered edit, for the demo's copy of it.</summary>
    private async Task<Demo.DemoDocGuard.Stored> StoredForDemoAsync(Guid docId)
    {
        await edits.FlushAsync(Context.ConnectionAborted);
        await using var tx = await db.Database.BeginTransactionAsync();
        var doc = await db.Docs.AsNoTracking().Where(d => d.Id == docId).Select(d => new { d.State, d.SnapshotSeq, d.Kind }).SingleAsync();
        var updates = await db.DocUpdates.AsNoTracking().Where(u => u.DocId == docId && u.Seq > doc.SnapshotSeq).OrderBy(u => u.Seq)
            .Select(u => u.Bytes).ToListAsync();
        await tx.CommitAsync();
        return new Demo.DemoDocGuard.Stored(doc.State, updates, doc.Kind);
    }

    /// <summary>Counts the edit in the doc's activity (once a person a day); the edit stands even if this can't be saved.</summary>
    private async Task CountEditAsync(Guid docId, Guid userId)
    {
        try
        {
            await activity.EditedAsync(db, docId, userId, Context.ConnectionAborted);
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException)
        {
        }
    }

    private DocsConnection Me() => registry.Get(Context.ConnectionId) ?? throw new HubException("This connection is closing.");

    private static OpenDoc Editing(DocsConnection me, Guid docId)
    {
        if (!me.Docs.TryGetValue(docId, out var open))
        {
            throw new HubException("Open the doc first.");
        }

        return open.CanEdit ? open : throw new HubException("Your role lets you read docs, not edit them.");
    }
}
