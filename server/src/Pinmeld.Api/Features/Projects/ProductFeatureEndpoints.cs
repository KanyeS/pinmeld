using System.ComponentModel.DataAnnotations;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Projects;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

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
        byProject.MapGet("/", ListAsync).Produces<List<FeatureResponse>>().WithSummary("The product's features, by name");
        byProject.MapPost("/", CreateAsync).Produces<FeatureResponse>(StatusCodes.Status201Created).WithSummary("Add a feature (Managers)");

        var features = app.MapGroup("/api/features").WithTags("Features").RequireAuthorization();
        features.MapPatch("/{featureId:guid}", UpdateAsync).Produces<FeatureResponse>().WithSummary("Rename a feature or change its patterns (Managers)");
        features.MapPut("/{featureId:guid}/audience", SetAudienceAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Aim the feature at teams: Viewers and Commenters outside them stop seeing its comments and docs (Managers)");
        features.MapDelete("/{featureId:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete a feature; its comments and docs stay in the product, with no feature (Managers)");

        app.MapGet("/api/orgs/{orgId:guid}/features/match", MatchAsync).WithTags("Features").RequireAuthorization().Produces<FeatureMatchResponse>()
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("The product and feature whose URL patterns best match ?url=, among products the caller can comment in; 204 if none");
        app.MapPut("/api/annotations/{annotationId:guid}/feature", SetCommentFeatureAsync).WithTags("Features").RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent).WithSummary("Put a comment in a feature of its product, or in none (Commenter and above)");
        return app;
    }

    internal static async Task<IResult> ListAsync(Guid projectId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        // Managers see every feature, to manage them; others only those they can see.
        var hidden = check.Role.Grants(Permission.ManageAccess) ? [] : await access.GetHiddenFeaturesAsync(check.OrganizationId.AsOrganization(), ct);
        var features = (await db.ProductFeatures.AsNoTracking().Where(f => f.ProjectId == projectId).ToListAsync(ct)).Where(f => !hidden.Contains(f.Id)).ToList();
        var ids = features.Select(f => f.Id).ToList();
        var audiences = (await db.Audiences.AsNoTracking().Where(a => a.ResourceType == AccessResourceType.Feature && ids.Contains(a.ResourceId)).ToListAsync(ct))
            .ToLookup(a => a.ResourceId, a => a.TeamId);
        var comments = await db.Annotations.AsNoTracking()
            .Where(a => a.FeatureId != null && ids.Contains(a.FeatureId.Value) && a.DeletedAt == null && a.Status == Domain.Annotations.AnnotationStatus.Open)
            .GroupBy(a => a.FeatureId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var docs = await db.Docs.AsNoTracking().Where(d => d.FeatureId != null && ids.Contains(d.FeatureId.Value) && d.DeletedAt == null)
            .GroupBy(d => d.FeatureId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return TypedResults.Ok(features.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(f => ToResponse(f, comments.GetValueOrDefault(f.Id), docs.GetValueOrDefault(f.Id)) with { Audience = [.. audiences[f.Id]] }).ToList());
    }

    private static async Task<IResult> CreateAsync(
        Guid projectId, CreateFeatureRequest request, AccessService access, PinmeldDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.ManageAccess, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (Lists(request.UrlPatterns, request.RepoPaths, out var patterns, out var paths) is { } invalid)
        {
            return invalid;
        }

        var name = request.Name.Trim();
        if ((await db.ProductFeatures.Where(f => f.ProjectId == projectId).Select(f => f.Name).ToListAsync(ct)).Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return Taken(name);
        }

        var feature = new ProductFeature
        {
            ProjectId = projectId, OrganizationId = check.OrganizationId, Name = name, UrlPatterns = patterns ?? [], RepoPaths = paths ?? [],
            IsRestricted = request.IsRestricted, CreatedAt = clock.GetUtcNow().UtcDateTime,
        };
        db.ProductFeatures.Add(feature);
        audit.Record(AuditActions.FeatureCreated, check.OrganizationId, "feature", feature.Id, new { feature.Name, projectId });
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/features/{feature.Id}", ToResponse(feature));
    }

    private static async Task<IResult> UpdateAsync(
        Guid featureId, UpdateFeatureRequest request, AccessService access, PinmeldDbContext db, AuditLog audit, CancellationToken ct)
    {
        var feature = await db.ProductFeatures.SingleOrDefaultAsync(f => f.Id == featureId, ct);
        if (feature is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckProjectAsync(feature.ProjectId.AsProduct(), Permission.ManageAccess, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (Lists(request.UrlPatterns, request.RepoPaths, out var patterns, out var paths) is { } invalid)
        {
            return invalid;
        }

        if (request.Name?.Trim() is { Length: > 0 } name && !name.Equals(feature.Name, StringComparison.Ordinal))
        {
            if ((await db.ProductFeatures.Where(f => f.ProjectId == feature.ProjectId && f.Id != featureId).Select(f => f.Name).ToListAsync(ct))
                .Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                return Taken(name);
            }

            feature.Name = name;
        }

        feature.UrlPatterns = patterns ?? feature.UrlPatterns;
        feature.RepoPaths = paths ?? feature.RepoPaths;
        feature.IsRestricted = request.IsRestricted ?? feature.IsRestricted;
        audit.Record(AuditActions.FeatureUpdated, feature.OrganizationId, "feature", feature.Id, request);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(ToResponse(feature));
    }

    private static async Task<IResult> DeleteAsync(Guid featureId, AccessService access, PinmeldDbContext db, AuditLog audit, CancellationToken ct)
    {
        var feature = await db.ProductFeatures.SingleOrDefaultAsync(f => f.Id == featureId, ct);
        if (feature is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckProjectAsync(feature.ProjectId.AsProduct(), Permission.ManageAccess, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        // Grants and audiences on it go with it; comments and docs stay in the product (the foreign keys clear their feature).
        await db.AccessGrants.Where(g => g.ResourceType == AccessResourceType.Feature && g.ResourceId == featureId).ExecuteDeleteAsync(ct);
        await db.Audiences.Where(a => a.ResourceType == AccessResourceType.Feature && a.ResourceId == featureId).ExecuteDeleteAsync(ct);
        db.ProductFeatures.Remove(feature);
        audit.Record(AuditActions.FeatureDeleted, feature.OrganizationId, "feature", feature.Id, new { feature.Name });
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> SetAudienceAsync(
        Guid featureId, SetAudienceRequest request, AccessService access, PinmeldDbContext db, AuditLog audit, CancellationToken ct)
    {
        var feature = await db.ProductFeatures.AsNoTracking().SingleOrDefaultAsync(f => f.Id == featureId, ct);
        if (feature is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckProjectAsync(feature.ProjectId.AsProduct(), Permission.ManageAccess, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var wanted = request.TeamIds.Distinct().ToList();
        if (await db.Teams.CountAsync(t => wanted.Contains(t.Id) && t.OrganizationId == feature.OrganizationId, ct) != wanted.Count)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["teamIds"] = ["Teams must be in this organisation."] });
        }

        await db.Audiences.Where(a => a.ResourceType == AccessResourceType.Feature && a.ResourceId == featureId).ExecuteDeleteAsync(ct);
        db.Audiences.AddRange(wanted.Select(t => new Audience
        {
            ResourceType = AccessResourceType.Feature, ResourceId = featureId, TeamId = t, OrganizationId = feature.OrganizationId,
        }));
        audit.Record(AuditActions.FeatureUpdated, feature.OrganizationId, "feature", featureId, new { audience = wanted });
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>For the extension: which product and feature a page belongs to, so it can pick them for a new comment.</summary>
    private static async Task<IResult> MatchAsync(Guid orgId, string? url, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (LivePageUrl.Normalize(url, matchQuery: true, matchHash: false) is not { } key)
        {
            return TypedResults.NoContent();
        }

        var roles = await access.GetProjectRolesAsync(orgId.AsOrganization(), ct);
        var commentable = roles.Where(r => r.Value.Grants(Permission.Comment)).Select(r => r.Key).ToList();
        var hidden = await access.GetHiddenFeaturesAsync(orgId.AsOrganization(), ct);
        var features = (await db.ProductFeatures.AsNoTracking().Where(f => commentable.Contains(f.ProjectId)).ToListAsync(ct)).Where(f => !hidden.Contains(f.Id)).ToList();
        var projects = await db.Projects.AsNoTracking().Where(p => commentable.Contains(p.Id) && !p.IsArchived).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var best = FeaturePatterns.Best(features.Where(f => projects.ContainsKey(f.ProjectId)), key);
        return best is null ? TypedResults.NoContent() : TypedResults.Ok(new FeatureMatchResponse(best.ProjectId, projects[best.ProjectId], best.Id, best.Name));
    }

    internal static async Task<IResult> SetCommentFeatureAsync(
        Guid annotationId, SetCommentFeatureRequest request, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var annotation = await db.Annotations.SingleOrDefaultAsync(a => a.Id == annotationId && a.DeletedAt == null, ct);
        if (annotation is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckCommentAsync(annotation.ProjectId.AsProduct(), annotation.FeatureId.AsFeature(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (request.FeatureId is { } featureId
            && (!await db.ProductFeatures.AnyAsync(f => f.Id == featureId && f.ProjectId == annotation.ProjectId, ct)
                || (await access.GetHiddenFeaturesAsync(annotation.OrganizationId.AsOrganization(), ct)).Contains(featureId)))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["featureId"] = ["That feature isn't in this comment's product."] });
        }

        // Which part of the product it's about is a label, not a change to what was said: no new version.
        await db.Annotations.Where(a => a.Id == annotationId).ExecuteUpdateAsync(u => u.SetProperty(a => a.FeatureId, request.FeatureId), ct);
        return TypedResults.NoContent();
    }

    /// <summary>Checks and cleans the pattern lists (null when not given).</summary>
    private static IResult? Lists(
        IReadOnlyList<string>? urlPatterns, IReadOnlyList<string>? repoPaths, out List<string>? patterns, out List<string>? paths)
    {
        patterns = null;
        paths = null;
        var errors = new Dictionary<string, string[]>();
        foreach (var (field, input, output) in new[] { ("urlPatterns", urlPatterns, 0), ("repoPaths", repoPaths, 1) })
        {
            if (input is null)
            {
                continue;
            }

            if (input.Count > ProductFeature.MaxPatterns)
            {
                errors[field] = [$"At most {ProductFeature.MaxPatterns}."];
                continue;
            }

            var cleaned = new List<string>();
            foreach (var raw in input)
            {
                if (FeaturePatterns.Normalize(raw, out var error) is { } value)
                {
                    if (value.Contains('\n', StringComparison.Ordinal))
                    {
                        error = "One pattern per line.";
                    }
                    else if (!cleaned.Contains(value, StringComparer.OrdinalIgnoreCase))
                    {
                        cleaned.Add(value);
                    }
                }

                if (error is not null)
                {
                    errors[field] = [error];
                }
            }

            if (output == 0)
            {
                patterns = cleaned;
            }
            else
            {
                paths = cleaned;
            }
        }

        return errors.Count > 0 ? TypedResults.ValidationProblem(errors) : null;
    }

    private static IResult Taken(string name) =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: $"There's already a feature called \"{name}\" in this product.");

    internal static FeatureResponse ToResponse(ProductFeature f, int openComments = 0, int docs = 0) =>
        new(f.Id, f.ProjectId, f.Name, f.UrlPatterns, f.RepoPaths, f.IsRestricted, f.CreatedAt, openComments, docs);
}
