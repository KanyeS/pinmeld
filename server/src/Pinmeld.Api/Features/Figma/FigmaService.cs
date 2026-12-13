using System.Collections.Concurrent;
using Pinmeld.Api.Features.Issues;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Domain.Figma;
using Pinmeld.Domain.Issues;
using Pinmeld.Domain.Storage;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Figma;

/// <summary>Nothing to call Figma with: no shared token, and no connected account to use.</summary>
internal sealed class FigmaAccountNeededException(string message) : InvalidOperationException(message);

/// <summary>
/// Pinmeld's side of Figma: whose account each call goes through, linking files to projects, and rendering their frames into
/// the media store, where they're kept until the file's version changes. Viewing a frame in Pinmeld never calls Figma.
/// </summary>
internal sealed class FigmaService(
    PinmeldDbContext db, FigmaClient figma, TrackerAccounts accounts, IntegrationSecrets secrets, IMediaStore store, StorageMeter meter, TimeProvider clock)
{
    /// <summary>Frames are rendered at twice their size, for sharp pictures on high-density screens…</summary>
    private const double Scale = 2;

    /// <summary>…unless that would be bigger than Figma renders (32 megapixels), when they're rendered smaller.</summary>
    private const double MaxPixels = 30_000_000;

    /// <summary>One render of a file at a time, so a page full of frames asks Figma once.</summary>
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Rendering = new();

    public Task<FigmaConnection?> ConnectionAsync(Guid organizationId, CancellationToken ct) =>
        db.FigmaConnections.SingleOrDefaultAsync(c => c.OrganizationId == organizationId, ct);

    /// <summary>
    /// The account renders and file reads go through: the shared token, else the render account Admins chose, else
    /// <paramref name="fallbackUserId"/>'s own connected account (so a project works before an Admin sets anything up).
    /// </summary>
    public async Task<FigmaAuth> RenderAuthAsync(Guid organizationId, Guid? fallbackUserId, CancellationToken ct)
    {
        var connection = await ConnectionAsync(organizationId, ct);
        if (connection?.ProtectedToken is { } token)
        {
            return new FigmaAuth(secrets.Unprotect(token), PersonalAccessToken: true);
        }

        foreach (var userId in new[] { connection?.RenderUserId, fallbackUserId }.OfType<Guid>().Distinct())
        {
            if (await OwnAsync(userId, ct) is { } own)
            {
                return own;
            }
        }

        throw new FigmaAccountNeededException(
            "Pinmeld has no Figma account to read files with. Connect your Figma account under Settings → Connected accounts, or ask an organisation Admin to set up Figma.");
    }

    /// <summary>Someone's own connected Figma account, refreshed if need be; null if they haven't connected one (or it stopped working).</summary>
    public async Task<FigmaAuth?> OwnAsync(Guid userId, CancellationToken ct)
    {
        if (!accounts.Available(TrackerKinds.Figma) || await accounts.AccountAsync(userId, TrackerKinds.Figma, ct) is not { } account)
        {
            return null;
        }

        return await accounts.TokenAsync(account, new TrackerSettings(), ct) is { } token
            ? new FigmaAuth(token.Auth.Token, PersonalAccessToken: false, account)
            : null;
    }

    /// <summary>Calls Figma; when it refuses someone's own token, that account is forgotten so they're asked to connect again.</summary>
    public async Task<T> WithAsync<T>(FigmaAuth auth, Func<FigmaAuth, Task<T>> call, CancellationToken ct)
    {
        try
        {
            return await call(auth);
        }
        catch (FigmaException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized && auth.Account is { } account)
        {
            await db.TrackerAccounts.Where(a => a.Id == account.Id).ExecuteDeleteAsync(ct);
            throw;
        }
    }

    /// <summary>Whether the organisation's Figma connection lets this project link files (it does when there's none yet).</summary>
    public async Task<bool> CoversAsync(Guid organizationId, Guid projectId, CancellationToken ct) =>
        await ConnectionAsync(organizationId, ct) is not { } connection || connection.Covers(projectId);

    /// <summary>Links a file to a project, reading its name and version (and the frames, given back for choosing from).</summary>
    public async Task<(FigmaFileLink Link, FigmaFileFrames File)> LinkAsync(
        Guid organizationId, Guid projectId, Guid? featureId, string fileKey, Guid userId, CancellationToken ct)
    {
        var auth = await RenderAuthAsync(organizationId, userId, ct);
        var file = await WithAsync(auth, a => figma.FramesAsync(a, fileKey, ct), ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var link = await db.FigmaFileLinks.Include(l => l.Frames).SingleOrDefaultAsync(l => l.ProjectId == projectId && l.FileKey == fileKey, ct);
        if (link is null)
        {
            link = new FigmaFileLink
            {
                OrganizationId = organizationId, ProjectId = projectId, FileKey = fileKey, Name = "", CreatedByUserId = userId, CreatedAt = now,
            };
            db.FigmaFileLinks.Add(link);
        }

        link.FeatureId = featureId;
        Apply(link, file.Meta, now);
        await db.SaveChangesAsync(ct);
        return (link, file);
    }

    /// <summary>The frames a linked file has now, for choosing from.</summary>
    public async Task<FigmaFileFrames> AvailableFramesAsync(FigmaFileLink link, Guid userId, CancellationToken ct)
    {
        var auth = await RenderAuthAsync(link.OrganizationId, userId, ct);
        var file = await WithAsync(auth, a => figma.FramesAsync(a, link.FileKey, ct), ct);
        Apply(link, file.Meta, clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        return file;
    }

    /// <summary>
    /// Sets which frames are shown, in order, with the pages each is a design for. Frames no longer chosen are dropped with
    /// their pictures; sizes and names come from <paramref name="available"/> (what the file has now).
    /// </summary>
    public async Task SetFramesAsync(FigmaFileLink link, IReadOnlyList<(string NodeId, IReadOnlyList<string> Patterns)> chosen,
        IReadOnlyList<FigmaFrameInfo> available, CancellationToken ct)
    {
        var keep = chosen.Select(c => c.NodeId).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in link.Frames.Where(f => !keep.Contains(f.NodeId)).ToList())
        {
            await DropImageAsync(link, gone, ct);
            link.Frames.Remove(gone);
            db.FigmaFrames.Remove(gone);
        }

        var position = 0;
        foreach (var (nodeId, patterns) in chosen)
        {
            var info = available.FirstOrDefault(a => a.NodeId == nodeId);
            var frame = link.Frames.FirstOrDefault(f => f.NodeId == nodeId);
            if (frame is null)
            {
                frame = new FigmaFrame { FileLinkId = link.Id, NodeId = nodeId, Name = info?.Name ?? nodeId };
                link.Frames.Add(frame);
                db.FigmaFrames.Add(frame);
            }

            if (info is not null)
            {
                frame.Name = Clip(info.Name, FigmaFileLink.MaxNameLength);
                frame.Width = info.Width;
                frame.Height = info.Height;
            }

            frame.PagePatterns = patterns;
            frame.Position = position++;
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Asks Figma whether the file changed (a cheap call); frames rendered at an older version are rendered again when next asked for.</summary>
    public async Task<bool> CheckAsync(FigmaFileLink link, Guid? userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        try
        {
            var auth = await RenderAuthAsync(link.OrganizationId, userId ?? link.CreatedByUserId, ct);
            var meta = await WithAsync(auth, a => figma.MetaAsync(a, link.FileKey, ct), ct);
            var changed = meta.Version != link.Version;
            Apply(link, meta, now);
            await db.SaveChangesAsync(ct);
            return changed;
        }
        catch (Exception ex) when (ex is FigmaException or FigmaAccountNeededException)
        {
            link.LastError = Clip(ex.Message, 1000);
            link.CheckedAt = now;
            await db.SaveChangesAsync(ct);
            throw;
        }
    }

    /// <summary>
    /// The frame's picture at the file's current version: rendered (with any other frames of the file that need it, in one
    /// request) and stored if it isn't yet. Null if Figma couldn't render it.
    /// </summary>
    public async Task<string?> ImageAsync(FigmaFileLink link, FigmaFrame frame, Guid? userId, CancellationToken ct)
    {
        if (Fresh(link, frame))
        {
            return frame.ImageKey;
        }

        var gate = Rendering.GetOrAdd(link.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            // Another request may have rendered it while this one waited.
            await db.Entry(frame).ReloadAsync(ct);
            if (Fresh(link, frame))
            {
                return frame.ImageKey;
            }

            await RenderAsync(link, userId, ct);
            return frame.ImageKey;
        }
        finally
        {
            gate.Release();
        }
    }

    private static bool Fresh(FigmaFileLink link, FigmaFrame frame) =>
        frame.ImageKey is not null && (frame.RenderedVersion == link.Version || link.Version is null);

    /// <summary>Renders every frame of the file not yet rendered at its current version.</summary>
    private async Task RenderAsync(FigmaFileLink link, Guid? userId, CancellationToken ct)
    {
        await db.Entry(link).Collection(l => l.Frames).LoadAsync(ct);
        var stale = link.Frames.Where(f => !Fresh(link, f)).OrderBy(f => f.Position).ToList();
        if (stale.Count == 0)
        {
            return;
        }

        if (await meter.RefusalAsync(link.OrganizationId, 0, ct) is { } full)
        {
            throw new FigmaException(full);
        }

        var auth = await RenderAuthAsync(link.OrganizationId, userId ?? link.CreatedByUserId, ct);

        // Big frames are rendered at a smaller scale, so they stay under Figma's limit; Figma takes one scale per request.
        foreach (var group in stale.GroupBy(f => ScaleFor(f)))
        {
            var urls = await WithAsync(auth, a => figma.RenderAsync(a, link.FileKey, [.. group.Select(f => f.NodeId)], group.Key, link.Version, ct), ct);
            foreach (var frame in group)
            {
                if (urls.GetValueOrDefault(frame.NodeId) is not { } url)
                {
                    continue;
                }

                var bytes = await figma.DownloadAsync(url, ct);
                await StoreAsync(link, frame, bytes, ct);
            }
        }
    }

    private static double ScaleFor(FigmaFrame frame)
    {
        var pixels = frame.Width * frame.Height;
        if (pixels <= 0 || pixels * Scale * Scale <= MaxPixels)
        {
            return Scale;
        }

        // Rounded down to two places, the way Figma takes it.
        return Math.Max(0.01, Math.Floor(Math.Sqrt(MaxPixels / pixels) * 100) / 100);
    }

    private async Task StoreAsync(FigmaFileLink link, FigmaFrame frame, byte[] bytes, CancellationToken ct)
    {
        var key = $"figma/{link.OrganizationId:N}/{link.Id:N}/{frame.Id:N}-{Guid.CreateVersion7():N}.png";
        using (var content = new MemoryStream(bytes, writable: false))
        {
            await store.PutAsync(key, content, "image/png", ct);
        }

        await DropImageAsync(link, frame, ct);
        db.StoredObjects.Add(new StoredObject
        {
            StorageKey = key, Kind = StoredObjectKinds.FigmaFrame, Size = bytes.Length, ContentType = "image/png",
            OrganizationId = link.OrganizationId, ProjectId = link.ProjectId, CreatedAt = clock.GetUtcNow().UtcDateTime,
        });
        frame.ImageKey = key;
        frame.RenderedVersion = link.Version;
        frame.RenderedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        meter.Added(link.OrganizationId, bytes.Length);
    }

    /// <summary>Deletes the frame's stored picture, if it has one.</summary>
    public async Task DropImageAsync(FigmaFileLink link, FigmaFrame frame, CancellationToken ct)
    {
        if (frame.ImageKey is not { } old)
        {
            return;
        }

        await store.DeleteAsync(old, ct);
        var row = await db.StoredObjects.SingleOrDefaultAsync(o => o.StorageKey == old, ct);
        if (row is not null)
        {
            db.StoredObjects.Remove(row);
            meter.Added(link.OrganizationId, -row.Size);
        }

        frame.ImageKey = null;
        frame.RenderedVersion = null;
    }

    private static void Apply(FigmaFileLink link, FigmaFileMeta meta, DateTime now)
    {
        link.Name = Clip(meta.Name, FigmaFileLink.MaxNameLength);
        link.Version = meta.Version is { Length: > 0 } v ? Clip(v, 64) : link.Version;
        link.LastModified = meta.LastModified ?? link.LastModified;
        link.CheckedAt = now;
        link.LastError = null;
    }

    private static string Clip(string text, int max) => text.Length > max ? text[..max] : text;
}
