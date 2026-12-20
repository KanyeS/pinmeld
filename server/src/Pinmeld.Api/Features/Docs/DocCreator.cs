using System.ComponentModel.DataAnnotations;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Live;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Docs;

/// <summary>Creates docs of every kind (see <see cref="IDocKind"/>), empty, where the person can.</summary>
internal sealed class DocCreator(
    AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, TimeProvider clock, FeatureSwitches features, IEnumerable<IDocKind> kinds)
{
    public async Task<IResult> CreateAsync(Guid orgId, CreateDocRequest request, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), request.ProjectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (DocNames.Validate(request.Folder, request.Title, out var folder, out var title) is { } invalid)
        {
            return invalid;
        }

        var kind = string.IsNullOrEmpty(request.Kind) ? DocKinds.Doc : request.Kind;
        if (!DocKinds.IsValid(kind))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kind"] = ["A doc's kind is \"doc\", \"board\", \"kanban\", \"site\" or \"sitemap\"."] });
        }

        if (kind == DocKinds.Board && !await features.IsEnabledAsync(Feature.Boards, ct))
        {
            return FeatureSwitchExtensions.TurnedOff(Feature.Boards);
        }

        if (kind == DocKinds.Kanban && !await features.IsEnabledAsync(Feature.Kanban, ct))
        {
            return FeatureSwitchExtensions.TurnedOff(Feature.Kanban);
        }

        if (kind == DocKinds.Site && !await features.IsEnabledAsync(Feature.Sites, ct))
        {
            return FeatureSwitchExtensions.TurnedOff(Feature.Sites);
        }

        if (kind == DocKinds.SiteMap && !await features.IsEnabledAsync(Feature.SiteMaps, ct))
        {
            return FeatureSwitchExtensions.TurnedOff(Feature.SiteMaps);
        }

        var prefix = request.KeyPrefix?.Trim().ToUpperInvariant();
        if (kind == DocKinds.Kanban && prefix is { Length: > 0 } && !KanbanBoard.IsValidPrefix(prefix))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["keyPrefix"] = ["A key prefix is 2 to 10 capital letters or digits, starting with a letter."],
            });
        }

        if (kind == DocKinds.Kanban && prefix is { Length: > 0 } && await db.KanbanBoards.AnyAsync(k => k.OrganizationId == orgId && k.KeyPrefix == prefix, ct))
        {
            return TypedResults.Conflict(new { title = $"Another kanban in this organisation already uses {prefix}." });
        }

        if (await DocNames.PathTakenAsync(db, orgId, request.ProjectId, DocPaths.Key(folder, title), null, ct))
        {
            return DocNames.Taken(folder, title);
        }

        if (await DocNames.FeatureProblemAsync(db, request.ProjectId, request.FeatureId, ct) is { } badFeature)
        {
            return badFeature;
        }

        if (request.FeatureId is { } featureId && (await access.GetHiddenFeaturesAsync(orgId.AsOrganization(), ct)).Contains(featureId))
        {
            return TypedResults.NotFound();
        }

        var userId = currentUser.Id!.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var doc = new Doc
        {
            OrganizationId = orgId, ProjectId = request.ProjectId, FeatureId = request.FeatureId, Kind = kind, CreatedByUserId = userId, CreatedAt = now, UpdatedByUserId = userId, UpdatedAt = now,
        };
        doc.Place(folder, title);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Docs.Add(doc);
        if (kinds.FirstOrDefault(k => k.Kind == kind) is { } special)
        {
            await special.StartAsync(doc, request, ct);
        }

        db.DocRevisions.Add(DocRevision.Of(doc, DocActions.Created, userId, now));
        await db.SaveChangesAsync(ct);
        await indexer.IndexDocAsync(doc, ct);
        await indexer.RelinkAsync(orgId, [doc.PathKey, doc.TitleKey], ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/docs/{doc.Id}", new DocSummaryResponse(doc.Id, doc.Folder, doc.Title, doc.UpdatedAt, [], Kind: doc.Kind, ProjectId: doc.ProjectId, FeatureId: doc.FeatureId));
    }
}
