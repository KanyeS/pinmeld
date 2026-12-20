using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Docs;

/// <param name="OrganizationId">The organisation, one the vault's owner can add docs to.</param>
/// <param name="ProjectId">The product whose space it goes in, or null for General.</param>
/// <param name="Version">The doc's version, as shown when the warning was read.</param>
/// <param name="Acknowledged">That the person has read the warning (<see cref="MovePreviewResponse"/>) and still wants to move it.</param>
public sealed record MoveToOrganizationRequest(Guid OrganizationId, Guid? ProjectId, int Version, bool Acknowledged);

/// <summary>One thing that changes when a doc leaves the vault.</summary>
/// <param name="Kind">What it's about: audience, history, links, backlinks, tasks, pictures, permanent.</param>
/// <param name="Items">The links, docs or other things it's about, by name, when there are some.</param>
public sealed record MoveWarningResponse(string Kind, string Message, IReadOnlyList<string>? Items = null);

/// <summary>What moving a doc from a vault to an organisation would do.</summary>
/// <param name="Destination">Where it would go: the organisation's name, then the space's.</param>
/// <param name="Warnings">What changes; shown to the person before they confirm.</param>
/// <param name="Blockers">Why it can't move as it is, if anything; empty when it can.</param>
public sealed record MovePreviewResponse(Guid DocId, string Title, string Destination, IReadOnlyList<MoveWarningResponse> Warnings, IReadOnlyList<string> Blockers);

/// <summary>
/// Moving a doc, board or kanban from a vault into one of its owner's organisations. Only that way round: nothing leaves an
/// organisation for a vault. The doc keeps its id, history, links and tasks; everything that says which organisation it's in
/// changes together, in one transaction. Because everyone who can see the space it lands in then sees it, and its whole
/// history, the move needs <see cref="MoveToOrganizationRequest.Acknowledged"/>: the warning comes first.
/// </summary>
internal static class DocMoveEndpoints
{
    public static void Map(RouteGroupBuilder docs)
    {
        docs.MapGet("/{docId:guid}/move-to-organization", PreviewAsync).Produces<MovePreviewResponse>()
            .WithSummary("What moving a doc from your vault to an organisation would do, to warn about it first: ?organizationId= (&projectId=)");
        docs.MapPost("/{docId:guid}/move-to-organization", MoveAsync).Produces<DocChangedResponse>()
            .WithSummary("Move a doc, board or kanban from your vault to an organisation, after reading the warning (acknowledged: true). It can't be moved back.");
    }

    private sealed record Plan(Doc Doc, MovePreviewResponse Preview);

    internal static async Task<IResult> PreviewAsync(
        Guid docId, Guid organizationId, Guid? projectId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var plan = await PlanAsync(docId, organizationId, projectId, access, db, ct);
        return plan.Result ?? TypedResults.Ok(plan.Plan!.Preview);
    }

    internal static async Task<IResult> MoveAsync(
        Guid docId, MoveToOrganizationRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer,
        DocEditBuffer edits, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        // Live edits are saved first, so the history that moves is complete.
        await edits.FlushAsync(ct);
        var (failed, plan) = await PlanAsync(docId, request.OrganizationId, request.ProjectId, access, db, ct);
        if (failed is not null)
        {
            return failed;
        }

        var (doc, preview) = plan!;
        if (preview.Blockers.Count > 0)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: preview.Blockers[0]);
        }

        if (!request.Acknowledged)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Read what moving it does first (GET this address with the same organisation and space), then send acknowledged: true.");
        }

        if (request.Version != doc.Version)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "The doc changed since you read the warning. Read it again.");
        }

        var vaultId = doc.OrganizationId;
        var target = request.OrganizationId;
        var userId = currentUser.Id!.Value;
        var now = clock.GetUtcNow().UtcDateTime;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var changed = await db.Docs.Where(d => d.Id == doc.Id && d.Version == doc.Version && d.DeletedAt == null).ExecuteUpdateAsync(u => u
            .SetProperty(d => d.OrganizationId, target)
            .SetProperty(d => d.ProjectId, request.ProjectId)
            .SetProperty(d => d.FeatureId, (Guid?)null)
            .SetProperty(d => d.IsTemplate, false)
            .SetProperty(d => d.Version, d => d.Version + 1)
            .SetProperty(d => d.UpdatedAt, now)
            .SetProperty(d => d.UpdatedByUserId, userId), ct);
        if (changed == 0)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "The doc changed since you read the warning. Read it again.");
        }

        // Everything else that says which organisation it's in. Its Yjs updates, assignees and task tags hang off the doc alone.
        await db.DocRevisions.Where(r => r.DocId == doc.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.OrganizationId, target), ct);
        await db.DocLinks.Where(l => l.SourceDocId == doc.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.OrganizationId, target), ct);
        await db.DocTags.Where(t => t.DocId == doc.Id).ExecuteUpdateAsync(u => u.SetProperty(t => t.OrganizationId, target), ct);
        await db.KanbanBoards.Where(k => k.DocId == doc.Id).ExecuteUpdateAsync(u => u
            .SetProperty(k => k.OrganizationId, target)
            .SetProperty(k => k.TrackerConnectionId, (Guid?)null)
            .SetProperty(k => k.SyncError, (string?)null), ct);
        await db.KanbanTasks.Where(t => t.DocId == doc.Id).ExecuteUpdateAsync(u => u.SetProperty(t => t.OrganizationId, target), ct);
        await db.StoredObjects.Where(o => o.DocId == doc.Id).ExecuteUpdateAsync(u => u
            .SetProperty(o => o.OrganizationId, target)
            .SetProperty(o => o.ProjectId, request.ProjectId), ct);

        var moved = await db.Docs.SingleAsync(d => d.Id == doc.Id, ct);
        db.DocRevisions.Add(DocEndpoints.Revision(moved, DocActions.Moved, userId, now));
        audit.Record(AuditActions.DocMovedFromVault, target, "doc", doc.Id, new { moved.Title, projectId = request.ProjectId });
        audit.Record(AuditActions.DocMovedFromVault, vaultId, "doc", doc.Id, new { moved.Title, organizationId = target });
        await db.SaveChangesAsync(ct);

        // Its search entry and links now belong to the organisation; links to its name resolve again in both places.
        await indexer.IndexDocAsync(moved, ct);
        await indexer.RelinkAsync(target, [moved.PathKey, moved.TitleKey], ct);
        await indexer.RelinkAsync(vaultId, [moved.PathKey, moved.TitleKey], ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var now2 = await access.CheckDocAsync(doc.Id.AsDoc(), Permission.View, ct);
        return TypedResults.Ok(new DocChangedResponse(await DocEndpoints.ResponseAsync(moved, now2.Access!, currentUser, db, ct), []));
    }

    /// <summary>
    /// Checks the move is allowed and works out what it would do. Returns an error result (not found, forbidden) or the plan,
    /// whose preview may still list blockers.
    /// </summary>
    private static async Task<(IResult? Result, Plan? Plan)> PlanAsync(
        Guid docId, Guid targetId, Guid? projectId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var doc = await db.Docs.AsNoTracking().SingleOrDefaultAsync(d => d.Id == docId && d.DeletedAt == null, ct);
        if (doc is null)
        {
            return (TypedResults.NotFound(), null);
        }

        // Only the vault's owner manages its docs, and only a vault's docs move this way.
        var check = await access.CheckDocHomeAsync(doc.Id.AsDoc(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return (check.Denied!, null);
        }

        if (!await Vaults.IsVaultAsync(db, doc.OrganizationId, ct))
        {
            return (TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Only docs in your vault can be moved to an organisation; nothing moves from an organisation into a vault."), null);
        }

        if (targetId == doc.OrganizationId || await Vaults.IsVaultAsync(db, targetId, ct))
        {
            return (TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["organizationId"] = ["Choose one of your organisations."] }), null);
        }

        // Into a space there where they could make a doc themselves; organisations they aren't in aren't revealed.
        var space = await access.CheckSpaceAsync(targetId.AsOrganization(), projectId.AsProduct(), Permission.Comment, ct);
        if (!space.IsAllowed)
        {
            return (space.Denied!, null);
        }

        var orgName = await db.Organizations.AsNoTracking().Where(o => o.Id == targetId).Select(o => o.Name).SingleAsync(ct);
        var spaceName = projectId is { } p ? await db.Projects.AsNoTracking().Where(x => x.Id == p).Select(x => x.Name).SingleAsync(ct) : "General";
        var blockers = await BlockersAsync(db, doc, targetId, projectId, orgName, ct);
        var warnings = await WarningsAsync(db, doc, targetId, projectId, orgName, spaceName, ct);
        return (null, new Plan(doc, new MovePreviewResponse(doc.Id, doc.Title, $"{orgName} › {spaceName}", warnings, blockers)));
    }

    private static async Task<List<string>> BlockersAsync(PinmeldDbContext db, Doc doc, Guid targetId, Guid? projectId, string orgName, CancellationToken ct)
    {
        var blockers = new List<string>();
        if (doc.Kind is not (DocKinds.Doc or DocKinds.Board or DocKinds.Kanban))
        {
            blockers.Add("Only docs, boards and kanbans can be moved to an organisation. Sites and site maps stay where they're made.");
        }

        if (await DocEndpoints.PathTakenAsync(db, targetId, projectId, doc.PathKey, doc.Id, ct))
        {
            blockers.Add($"There's already a doc called \"{doc.Title}\"{(doc.Folder.Length > 0 ? $" in {doc.Folder}" : "")} there. Rename one of them first.");
        }

        if (doc.Kind == DocKinds.Kanban)
        {
            var prefix = await db.KanbanBoards.AsNoTracking().Where(k => k.DocId == doc.Id).Select(k => k.KeyPrefix).SingleOrDefaultAsync(ct);
            if (prefix is not null && await db.KanbanBoards.AnyAsync(k => k.OrganizationId == targetId && k.KeyPrefix == prefix, ct))
            {
                blockers.Add($"{orgName} already has a kanban whose tasks are {prefix}-1, {prefix}-2… Change this kanban's key first, so its tasks keep their own names.");
            }
        }

        return blockers;
    }

    private static async Task<List<MoveWarningResponse>> WarningsAsync(
        PinmeldDbContext db, Doc doc, Guid targetId, Guid? projectId, string orgName, string spaceName, CancellationToken ct)
    {
        var where = projectId is null ? $"everyone in {orgName}" : $"everyone with access to {spaceName} in {orgName}";
        var warnings = new List<MoveWarningResponse>
        {
            new("audience", $"It stops being private: {where} will be able to see it, and edit it if their role allows."),
        };

        var revisions = await db.DocRevisions.CountAsync(r => r.DocId == doc.Id, ct);
        if (revisions > 1)
        {
            warnings.Add(new("history", $"Its history goes with it: they'll be able to see all {revisions} earlier versions, and who made them."));
        }

        // Its links to other vault docs: nobody else can follow them, and they may come to mean a doc of the organisation's.
        var vaultId = doc.OrganizationId;
        var toVault = await (
                from l in db.DocLinks.AsNoTracking()
                where l.SourceDocId == doc.Id && l.TargetDocId != null
                join d in db.Docs on l.TargetDocId equals d.Id
                where d.OrganizationId == vaultId && d.Id != doc.Id
                select d.Title)
            .Distinct().ToListAsync(ct);
        if (toVault.Count > 0)
        {
            warnings.Add(new("links", $"It links to or shows {Count(toVault.Count, "doc")} in your vault. Nobody else can open those, and once it's in {orgName} the links look for docs there instead.",
                [.. toVault.Order(StringComparer.OrdinalIgnoreCase)]));
        }

        var fromVault = await (
                from l in db.DocLinks.AsNoTracking()
                where l.TargetDocId == doc.Id && l.OrganizationId == vaultId && l.SourceDocId != doc.Id
                join d in db.Docs on l.SourceDocId equals d.Id
                where d.DeletedAt == null
                select d.Title)
            .Distinct().ToListAsync(ct);
        if (fromVault.Count > 0)
        {
            warnings.Add(new("backlinks", $"{Count(fromVault.Count, "doc")} in your vault link to it. They'll still work for you, as links into {orgName}.",
                [.. fromVault.Order(StringComparer.OrdinalIgnoreCase)]));
        }

        if (doc.Kind == DocKinds.Kanban)
        {
            var tasks = await db.KanbanTasks.CountAsync(t => t.DocId == doc.Id, ct);
            var synced = await db.KanbanBoards.AnyAsync(k => k.DocId == doc.Id && k.TrackerConnectionId != null, ct);
            warnings.Add(new("tasks", $"Its {Count(tasks, "task")} move with it and keep their keys"
                + (synced ? ", and it stops syncing with its issue tracker (connect one of the organisation's again after)." : ".")));
        }

        var pictures = await db.StoredObjects.Where(o => o.DocId == doc.Id).Select(o => (long?)o.Size).SumAsync(ct) ?? 0;
        if (pictures > 0)
        {
            warnings.Add(new("pictures", $"Its pictures ({Megabytes(pictures)}) count towards {orgName}'s storage from then on."));
        }

        if (doc.IsTemplate)
        {
            warnings.Add(new("template", "It stops being one of your templates."));
        }

        warnings.Add(new("permanent", "It can't be moved back to your vault. To keep a private copy, duplicate it in your vault first."));
        return warnings;
    }

    private static string Megabytes(long bytes) => bytes < 1_000_000 ? $"{Math.Max(1, bytes / 1000)} KB" : $"{bytes / 1_000_000.0:0.#} MB";

    private static string Count(int n, string thing) => n == 1 ? $"1 {thing}" : $"{n} {thing}s";
}
