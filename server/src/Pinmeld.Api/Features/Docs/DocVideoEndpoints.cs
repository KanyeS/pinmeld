using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Storage;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Docs;

/// <param name="Id">The video's id in the doc.</param>
/// <param name="Url">Its address, for the doc's text.</param>
/// <param name="Embed">What to put in the doc's text to play it there: <c>![[video:url]]</c>.</param>
public sealed record DocVideoResponse(string Id, string Url, string Embed);

/// <summary>A one-off way to add a video to a doc from a terminal (an AI assistant's, through MCP): see <see cref="UploadTokens"/>.</summary>
/// <param name="UploadUrl">POST the video here, with the token in the <c>X-Pinmeld-Upload-Token</c> header.</param>
/// <param name="Command">A curl command that does it, given <c>video.webm</c> (or <c>.mp4</c>) in the current folder.</param>
public sealed record DocVideoUploadTicket(string UploadUrl, string Token, DateTime ExpiresAt, string Command);

internal sealed class DocVideoUploadTokens(IDataProtectionProvider protection, TimeProvider clock)
    : UploadTokens(protection, clock, "Pinmeld.Docs.VideoUpload.v1");

/// <summary>
/// Videos in docs: dropped in, or uploaded by an AI assistant (a recording it made), kept in the media store like the doc's
/// pictures and played by <c>![[video:/api/docs/{docId}/videos/{id}]]</c>. A video belongs to its doc: anyone who can read
/// the doc can play it, and anyone who can edit it adds them. A copy of the doc gets its own (<see cref="DocCopyEndpoints"/>).
/// Videos elsewhere (YouTube, Vimeo, a file's address) are never fetched by the server: the reader's browser plays them.
/// </summary>
internal static partial class DocVideoEndpoints
{
    public static IEndpointRouteBuilder MapDocVideoEndpoints(this IEndpointRouteBuilder app)
    {
        var docs = app.MapGroup("/api/docs").WithTags("Docs").RequireAuthorization();
        docs.MapPost("/{docId:guid}/videos", DocVideos.UploadAsync).Produces<DocVideoResponse>(StatusCodes.Status201Created)
            .WithMetadata(new RequestSizeLimitAttribute(DocVideos.MaxBytes + (64 * 1024)))
            .NotLoadLimited() // streamed to a temporary file for as long as the upload takes
            .WithSummary("Add a video to a doc you can edit: WebM or MP4, at most 100 MB, sent as the body. Put the embed it returns in the text to play it there");
        docs.MapGet("/{docId:guid}/videos/{videoId}", DocVideos.GetAsync).WithSummary("A video in a doc, or the part of it a Range header asks for");
        app.MapPost("/api/docs/videos/uploads", DocVideos.TokenUploadAsync).WithTags("Docs").AllowAnonymous().Produces<DocVideoResponse>(StatusCodes.Status201Created)
            .WithMetadata(new RequestSizeLimitAttribute(DocVideos.MaxBytes + (64 * 1024)))
            .NotLoadLimited()
            .WithSummary("Add a video to a doc with a one-off token from get_doc_video_upload_url (MCP), in the X-Pinmeld-Upload-Token header: WebM or MP4, sent as the body");
        return app;
    }
}
