using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Features.Live;
using Pinmeld.Api.Hosting;
using Pinmeld.Api.Network;
using Pinmeld.Domain.Users;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Presence;

/// <summary>
/// Live cursors and selections between people in the same organisation on the same page. Nothing is stored.
/// <para>Pages are identified by a hash the extension computes from the page's address, so the server never sees URLs.
/// Cursor and selection payloads are relayed as they are; their size is capped by the hub's maximum message size.</para>
/// <para>Server → client: <c>peerJoin(page, peer)</c>, <c>peerLeave(page, peerId)</c>, <c>cursor(page, peerId, position)</c>,
/// <c>select(page, peerId, anchor|null)</c>, <c>idle(page, peerId, null)</c>.</para>
/// </summary>
[Authorize(AuthenticationSchemes = PresenceTicketHandler.SchemeName)]
internal sealed class PresenceHub(PresenceRegistry registry, PinmeldDbContext db, IOptions<PresenceOptions> options, TimeProvider clock,
    FeatureSwitches features, NetworkAccess network) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var ct = Context.ConnectionAborted;
        if (await LiveIdentity.LoadAsync(Context, db, ct) is not { } user)
        {
            Context.Abort();
            return;
        }

        var stamp = user.SecurityStamp;
        var peer = LiveIdentity.PeerFor(user);
        var bucket = LiveIdentity.AttachBucket(Context, options.Value, clock);
        var connection = new PresenceConnection(Context.ConnectionId, Context, peer, stamp, Context.GetHttpContext()?.Connection.RemoteIpAddress, bucket)
        {
            Organizations = await OrganizationsAsync(user, db, ct),
        };
        if (!registry.TryAdd(connection) || !await LiveIdentity.StillAllowedAsync(Context, Feature.LiveCursors, features, network))
        {
            Context.Abort();
        }
    }

    public override Task OnDisconnectedAsync(Exception? exception) => registry.RemoveAsync(Context.ConnectionId);

    /// <summary>Goes live on a page. Returns the people already on it, including this person's other tabs or browsers.</summary>
    public async Task<IReadOnlyList<PresencePeer>> Join(string page) => await registry.JoinAsync(Me(), ValidPage(page));

    public Task Leave(string page) => registry.LeaveAsync(Me(), ValidPage(page));

    /// <summary>Where the pointer is: an element path with fractions of its box, or document coordinates.</summary>
    public Task Cursor(string page, JsonElement position) => registry.RelayAsync(Me(), ValidPage(page), "cursor", position);

    /// <summary>The selected text or element as an anchor, or null when nothing is selected.</summary>
    public Task Select(string page, JsonElement? anchor) => registry.RelayAsync(Me(), ValidPage(page), "select", anchor);

    /// <summary>The tab was hidden or the pointer left the window.</summary>
    public Task Idle(string page) => registry.RelayAsync(Me(), ValidPage(page), "idle", null);

    /// <summary>Organisations in which the user can view at least one project.</summary>
    internal static async Task<IReadOnlySet<Guid>> OrganizationsAsync(User user, PinmeldDbContext db, CancellationToken ct) =>
        (await AccessService.VisibleProjectsAsync(user, db, ct)).Select(p => p.Project.OrganizationId).ToHashSet();

    private PresenceConnection Me() =>
        registry.Get(Context.ConnectionId) ?? throw new HubException("This connection is closing.");

    /// <summary>A page is the lowercase hex SHA-256 of its key.</summary>
    private static string ValidPage(string? page) =>
        page is { Length: 64 } && page.All(char.IsAsciiHexDigitLower) ? page : throw new HubException("Unknown page.");
}

/// <summary>Each person's colour, the same on every page and for everyone looking.</summary>
internal static class PresenceColors
{
    private static readonly string[] Palette =
    [
        "#F24E1E", "#A259FF", "#1ABCFE", "#0ACF83", "#FF7262", "#9747FF",
        "#E8A100", "#E84393", "#00A3A3", "#FF8A00", "#4F7CFF", "#14AE5C",
    ];

    public static string For(Guid userId)
    {
        var hash = 17u;
        foreach (var b in userId.ToByteArray())
        {
            hash = unchecked((hash * 31) + b);
        }

        return Palette[hash % (uint)Palette.Length];
    }
}

/// <summary>
/// Drops messages over the connection's rate; a flood closes the connection. Used by the presence and docs hubs.
/// Calls the client waits for an answer from are refused with an error instead of dropped.
/// </summary>
internal sealed class PresenceRateFilter(IOptions<PresenceOptions> options) : IHubFilter
{
    private static readonly HashSet<string> Answered = new(StringComparer.Ordinal)
    {
        nameof(PresenceHub.Join), nameof(PresenceHub.Leave), "Open", "Close", "Update", "Snapshot",
    };

    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocationContext, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        if (LiveIdentity.BucketOf(invocationContext.Context) is { } bucket && !bucket.TryTake())
        {
            // A whole second's allowance refused in a row is a flood, not a fast mouse.
            if (bucket.Strikes >= options.Value.MessagesPerSecond)
            {
                invocationContext.Context.Abort();
            }

            if (Answered.Contains(invocationContext.HubMethodName))
            {
                throw new HubException("Too many messages. Slow down.");
            }

            return null;
        }

        return await next(invocationContext);
    }
}

/// <summary>Who is on a live connection (presence or docs hub), checked against the database when it opens.</summary>
internal static class LiveIdentity
{
    private const string BucketKey = "pinmeld.bucket";

    /// <summary>The user behind the connection's ticket, if they still exist, aren't disabled and haven't been signed out everywhere since.</summary>
    public static async Task<User?> LoadAsync(HubCallerContext context, PinmeldDbContext db, CancellationToken ct)
    {
        if (!Guid.TryParse(context.User?.FindFirst(PinmeldClaims.Subject)?.Value, out var userId))
        {
            return null;
        }

        var stamp = context.User!.FindFirst(PresenceTicketHandler.StampClaim)?.Value ?? "";
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, ct);
        return user is { IsDisabled: false } && string.Equals(user.SecurityStamp, stamp, StringComparison.Ordinal) ? user : null;
    }

    /// <summary>
    /// Whether the connection can stay. Ask once it's registered: whoever opened it counts as connected before that, so an
    /// administrator could have turned the feature off, or changed the networks it's allowed from, without this one being closed.
    /// </summary>
    public static async Task<bool> StillAllowedAsync(HubCallerContext context, Feature feature, FeatureSwitches features, NetworkAccess network) =>
        await features.IsEnabledAsync(feature, context.ConnectionAborted)
        && network.KeepsOpen((await network.CurrentAsync(context.ConnectionAborted)).List, context.GetHttpContext()?.Connection.RemoteIpAddress);

    /// <summary>A new peer id for this connection, with the person's name and colour.</summary>
    public static PresencePeer PeerFor(User user) => new(Guid.NewGuid().ToString("N"), user.Id, user.Name, PresenceColors.For(user.Id), user.DisplayName);

    public static TokenBucket AttachBucket(HubCallerContext context, PresenceOptions options, TimeProvider clock)
    {
        var bucket = new TokenBucket(options.MessagesPerSecond, clock);
        context.Items[BucketKey] = bucket;
        return bucket;
    }

    public static TokenBucket? BucketOf(HubCallerContext context) => context.Items.TryGetValue(BucketKey, out var value) ? value as TokenBucket : null;
}
