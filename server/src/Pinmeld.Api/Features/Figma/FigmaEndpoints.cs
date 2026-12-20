using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Features.Annotations;
using Pinmeld.Api.Features.Issues;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Figma;
using Pinmeld.Domain.Issues;
using Pinmeld.Domain.Projects;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Figma;

/// <param name="AppAvailable">An instance Admin has set up the Figma OAuth app, so people can connect their own Figma accounts.</param>
/// <param name="Exists">An organisation Admin has saved Figma settings. Without them, files are read with the account of whoever links them.</param>
/// <param name="RenderUserId">Without a token: whose connected Figma account renders frames.</param>
/// <param name="TokenExpiresSoon">The token stops working within 14 days.</param>
public sealed record FigmaConnectionResponse(
    bool AppAvailable, bool Exists, bool HasToken, string? TokenLogin, DateTime? TokenExpiresAt, bool TokenExpiresSoon,
    Guid? RenderUserId, string? RenderUserName, bool AllProjects, List<Guid> ProjectIds, string? LastError, DateTime? UpdatedAt);

/// <param name="Token">A Figma personal access token, from an account with a Full or Dev seat. Leave out to keep the current one.</param>
/// <param name="ClearToken">Forget the saved token.</param>
/// <param name="TokenExpiresAt">When the token expires, as chosen when it was made in Figma, so Admins are warned before then.</param>
/// <param name="RenderUserId">Without a token: an organisation member whose connected Figma account renders frames.</param>
public sealed record SaveFigmaConnectionRequest(
    [property: MaxLength(500)] string? Token, bool ClearToken, DateTime? TokenExpiresAt, Guid? RenderUserId, bool AllProjects = true, List<Guid>? ProjectIds = null);

/// <param name="ImageUrl">The frame's picture, rendered by Pinmeld (it's rendered when first asked for).</param>
/// <param name="FigmaUrl">The frame in Figma.</param>
/// <param name="PagePatterns">The page addresses it's a design for; empty means those of the file's feature.</param>
public sealed record FigmaFrameResponse(
    Guid Id, string NodeId, string Name, double Width, double Height, List<string> PagePatterns, string ImageUrl, string FigmaUrl, DateTime? RenderedAt);

public sealed record FigmaFileResponse(
    Guid Id, string FileKey, string Name, string Url, Guid? FeatureId, string? Version, DateTime? LastModified, DateTime? CheckedAt, string? LastError,
    List<FigmaFrameResponse> Frames);

/// <param name="Chosen">Already shown in Pinmeld.</param>
public sealed record FigmaAvailableFrameResponse(string NodeId, string Name, string Page, double Width, double Height, bool Chosen);

public sealed record FigmaFileLinkedResponse(FigmaFileResponse File, List<FigmaAvailableFrameResponse> Available);

/// <param name="Url">The file's address in Figma (or its key). A frame's address chooses that frame too.</param>
/// <param name="FeatureId">The product feature the file is the design for, so the feature's pages are compared with it.</param>
public sealed record LinkFigmaFileRequest([property: Required, MaxLength(2000)] string? Url, Guid? FeatureId);

public sealed record ChosenFigmaFrame([property: Required, MaxLength(FigmaFrame.MaxNodeIdLength)] string? NodeId, List<string>? PagePatterns);

/// <param name="Frames">The frames to show, in order; any not listed are dropped.</param>
public sealed record UpdateFigmaFileRequest(Guid? FeatureId, [property: Required] List<ChosenFigmaFrame>? Frames);

/// <summary>A frame that's a design for a page, with the file it's from.</summary>
public sealed record FigmaDesignResponse(Guid FileId, string FileName, FigmaFrameResponse Frame);

/// <summary>The design a comment was made against, and where in it (in the frame's own pixels).</summary>
/// <param name="X">From the frame's left edge, in its own pixels.</param>
/// <param name="Y">From the frame's top edge, in its own pixels.</param>
public sealed record SetCommentDesignRequest([property: Required] Guid? FrameId, [property: Range(-100_000, 100_000)] double X, [property: Range(-100_000, 100_000)] double Y);

/// <summary>
/// Figma, organisation by organisation and project by project. Organisation Admins choose the account Pinmeld renders frames
/// with; project Admins link files and choose the frames to show; anyone who can see the project sees them.
/// </summary>
internal static class FigmaEndpoints
{
    public static IEndpointRouteBuilder MapFigmaEndpoints(this IEndpointRouteBuilder app)
    {
        var org = app.MapGroup("/api/orgs/{orgId:guid}/figma").WithTags("Figma").RequireAuthorization();
        org.MapGet("/", FigmaConnections.GetAsync).Produces<FigmaConnectionResponse>().WithSummary("The organisation's Figma settings (organisation Admins)");
        org.MapPut("/", FigmaConnections.SaveAsync).Produces<FigmaConnectionResponse>()
            .WithSummary("Choose the Figma account Pinmeld reads files and renders frames with, and the projects that can link Figma files");
        org.MapDelete("/", FigmaConnections.RemoveAsync).Produces(StatusCodes.Status204NoContent);

        var files = app.MapGroup("/api/projects/{projectId:guid}/figma").WithTags("Figma").RequireAuthorization();
        files.MapGet("/files", FigmaFiles.ListAsync).Produces<List<FigmaFileResponse>>().WithSummary("The Figma files linked to the project, with the frames shown");
        files.MapPost("/files", FigmaFiles.LinkAsync).Produces<FigmaFileLinkedResponse>(StatusCodes.Status201Created)
            .WithSummary("Link a Figma file to the project (project Admins), and list its frames to choose from");
        files.MapGet("/files/{fileId:guid}/available", FigmaFiles.AvailableAsync).Produces<List<FigmaAvailableFrameResponse>>()
            .WithSummary("The frames the file has now, to choose from (project Admins)");
        files.MapPut("/files/{fileId:guid}", FigmaFiles.UpdateAsync).Produces<FigmaFileResponse>()
            .WithSummary("Choose the file's feature and the frames to show, with the pages each is a design for (project Admins)");
        files.MapDelete("/files/{fileId:guid}", FigmaFiles.UnlinkAsync).Produces(StatusCodes.Status204NoContent);
        files.MapPost("/files/{fileId:guid}/check", FigmaFiles.CheckAsync).Produces<FigmaFileResponse>()
            .WithSummary("Ask Figma whether the file changed; changed frames are rendered again when next shown");
        files.MapGet("/designs", FigmaDesigns.ForPageAsync).Produces<List<FigmaDesignResponse>>()
            .WithSummary("The frames that are designs for a page address, for comparing the page with its design");

        app.MapGet("/api/orgs/{orgId:guid}/figma/frame", FigmaDesigns.FrameAsync).WithTags("Figma").RequireAuthorization().Produces<FigmaDesignResponse>()
            .WithSummary("A Figma frame shown in a doc or on a board (![[figma:…]]), from a product the caller can see that has it linked");
        app.MapPut("/api/annotations/{annotationId:guid}/design", FigmaDesigns.SetCommentDesignAsync).WithTags("Figma").RequireAuthorization()
            .Produces<CommentDesignResponse>()
            .WithSummary("Say which Figma frame your comment was made against, and where in it (once, by the comment's author)");
        app.MapGet("/api/figma/frames/{frameId:guid}/image", FigmaDesigns.ImageAsync).WithTags("Figma").RequireAuthorization()
            .WithSummary("A frame's picture, rendered from Figma when first asked for and kept until the file changes");
        return app;
    }
}
