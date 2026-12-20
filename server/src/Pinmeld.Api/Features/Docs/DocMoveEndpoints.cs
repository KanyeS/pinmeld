using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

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
        docs.MapGet("/{docId:guid}/move-to-organization", DocMover.PreviewAsync).Produces<MovePreviewResponse>()
            .WithSummary("What moving a doc from your vault to an organisation would do, to warn about it first: ?organizationId= (&projectId=)");
        docs.MapPost("/{docId:guid}/move-to-organization", DocMover.MoveAsync).Produces<DocChangedResponse>()
            .WithSummary("Move a doc, board or kanban from your vault to an organisation, after reading the warning (acknowledged: true). It can't be moved back.");
    }
}
