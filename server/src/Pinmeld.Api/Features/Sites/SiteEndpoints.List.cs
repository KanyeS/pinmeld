using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Live;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Sites;

/// <summary>A hosted site in the list of sites: what it is, its live version, and the comments on it.</summary>
/// <param name="Url">Where it's served, from the server's root: <c>/sites/{slug}/</c>.</param>
/// <param name="LiveVersion">The version being served; null while nothing has been uploaded (or only blocked versions).</param>
/// <param name="ScanStatus">What the checks found in the live version: clean, warnings or blocked; null without one.</param>
/// <param name="OpenComments">Open comments on its pages, in products the caller can see.</param>
/// <param name="LastActivityAt">The latest upload or comment.</param>
/// <param name="ProjectId">The product whose space it's in, or null for General.</param>
public sealed record HostedSiteSummaryResponse(
    Guid DocId, Guid OrganizationId, string OrganizationName, string Title, string Folder, string Description, string Url, int? LiveVersion,
    string? ScanStatus, int FileCount, long Bytes, DocActor? UploadedBy, DateTime? UploadedAt, int OpenComments, int ResolvedComments,
    DateTime LastActivityAt, string? Icon = null, string? Color = null, Guid? ProjectId = null);

internal static partial class SiteEndpoints
{
    private static void MapSiteList(IEndpointRouteBuilder app) =>
        app.MapGet("/api/sites", SiteQueries.ListAsync).WithTags("Sites").RequireAuthorization().Produces<List<HostedSiteSummaryResponse>>()
            .WithSummary("Every hosted site the caller can see, in every organisation, with its description and comments");
}
