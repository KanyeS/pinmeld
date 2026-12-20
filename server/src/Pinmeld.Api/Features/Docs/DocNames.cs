using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Live;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Docs;

/// <summary>
/// Where a doc can go: checks on its folder, title, space and feature, and the answers when one isn't allowed.
/// </summary>
internal static class DocNames
{
    /// <summary>Why a doc can't be put in <paramref name="featureId"/>: it must be a feature of the doc's product. Null when it can.</summary>
    internal static async Task<IResult?> FeatureProblemAsync(PinmeldDbContext db, Guid? projectId, Guid? featureId, CancellationToken ct) =>
        featureId is not { } id ? null
        : projectId is { } p && await db.ProductFeatures.AnyAsync(f => f.Id == id && f.ProjectId == p, ct) ? null
        : Invalid("featureId", "A doc's feature must be one of its product's.");

    /// <summary>Whether a doc other than <paramref name="except"/> already has this path in the space.</summary>
    internal static Task<bool> PathTakenAsync(PinmeldDbContext db, Guid orgId, Guid? projectId, string pathKey, Guid? except, CancellationToken ct) =>
        db.Docs.AnyAsync(d => d.OrganizationId == orgId && d.ProjectId == projectId && d.DeletedAt == null && d.PathKey == pathKey && d.Id != except, ct);

    internal static IResult? Validate(string? folderInput, string? titleInput, out string folder, out string title)
    {
        folder = DocPaths.NormalizeFolder(folderInput, out var folderError) ?? "";
        title = DocPaths.NormalizeTitle(titleInput, out var titleError) ?? "";
        return titleError is not null ? Invalid("title", titleError) : folderError is not null ? Invalid("folder", folderError) : null;
    }

    internal static IResult Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    internal static IResult Taken(string folder, string title) =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
            title: folder.Length > 0 ? $"There's already a doc called \"{title}\" in {folder}." : $"There's already a doc called \"{title}\".");

    internal static IResult Conflict(string title) => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: title);
}
