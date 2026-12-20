using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Projects;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Projects;

/// <param name="UrlPatterns">Page addresses that belong to it, with * for any run of characters, e.g. shop.example.com/checkout*.</param>
/// <param name="RepoPaths">Paths in the product's repository that belong to it, as globs, e.g. src/checkout/**.</param>
/// <param name="IsRestricted">Only people given access to the feature itself (and Admins) see it.</param>
/// <param name="OpenComments">Open comments in it.</param>
/// <param name="Docs">Docs in it.</param>
/// <param name="Audience">The teams it's aimed at: Viewers and Commenters outside them don't see it. Empty for everyone with access.</param>
public sealed record FeatureResponse(
    Guid Id, Guid ProjectId, string Name, IReadOnlyList<string> UrlPatterns, IReadOnlyList<string> RepoPaths, bool IsRestricted, DateTime CreatedAt,
    int OpenComments = 0, int Docs = 0, IReadOnlyList<Guid>? Audience = null);

/// <param name="TeamIds">The teams; empty for everyone with access.</param>
public sealed record SetAudienceRequest(IReadOnlyList<Guid> TeamIds);

public sealed record CreateFeatureRequest(
    [property: Required, StringLength(ProductFeature.MaxNameLength, MinimumLength = 1)] string Name,
    IReadOnlyList<string>? UrlPatterns = null, IReadOnlyList<string>? RepoPaths = null, bool IsRestricted = false);

/// <summary>Only the fields that are present change.</summary>
public sealed record UpdateFeatureRequest(
    [property: StringLength(ProductFeature.MaxNameLength, MinimumLength = 1)] string? Name = null,
    IReadOnlyList<string>? UrlPatterns = null, IReadOnlyList<string>? RepoPaths = null, bool? IsRestricted = null);

/// <summary>The product and feature a page address belongs to, by features' URL patterns.</summary>
public sealed record FeatureMatchResponse(Guid ProjectId, string ProjectName, Guid FeatureId, string FeatureName);

/// <param name="FeatureId">The feature, or null for none.</param>
public sealed record SetCommentFeatureRequest(Guid? FeatureId);

/// <summary>
/// Features: named parts of a product, with the page addresses (and repository paths) that belong to them. Everyone who
/// can see a product sees its features; its Managers (and the organisation's Admins) add, change and delete them.
/// </summary>
internal static class ProductFeatureEndpoints
{
    public static IEndpointRouteBuilder MapProductFeatureEndpoints(this IEndpointRouteBuilder app)
    {
        var byProject = app.MapGroup("/api/projects/{projectId:guid}/features").WithTags("Features").RequireAuthorization();
        byProject.MapGet("/", ProductFeatures.ListAsync).Produces<List<FeatureResponse>>().WithSummary("The product's features, by name");
        byProject.MapPost("/", ProductFeatures.CreateAsync).Produces<FeatureResponse>(StatusCodes.Status201Created).WithSummary("Add a feature (Managers)");

        var features = app.MapGroup("/api/features").WithTags("Features").RequireAuthorization();
        features.MapPatch("/{featureId:guid}", ProductFeatures.UpdateAsync).Produces<FeatureResponse>().WithSummary("Rename a feature or change its patterns (Managers)");
        features.MapPut("/{featureId:guid}/audience", ProductFeatures.SetAudienceAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Aim the feature at teams: Viewers and Commenters outside them stop seeing its comments and docs (Managers)");
        features.MapDelete("/{featureId:guid}", ProductFeatures.DeleteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete a feature; its comments and docs stay in the product, with no feature (Managers)");

        app.MapGet("/api/orgs/{orgId:guid}/features/match", ProductFeatures.MatchAsync).WithTags("Features").RequireAuthorization().Produces<FeatureMatchResponse>()
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("The product and feature whose URL patterns best match ?url=, among products the caller can comment in; 204 if none");
        app.MapPut("/api/annotations/{annotationId:guid}/feature", ProductFeatures.SetCommentFeatureAsync).WithTags("Features").RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent).WithSummary("Put a comment in a feature of its product, or in none (Commenter and above)");
        return app;
    }
}
