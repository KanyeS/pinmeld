using System.Text.RegularExpressions;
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

/// <param name="Id">The picture's id in the doc.</param>
/// <param name="Url">Its address, for the doc's Markdown: <c>![alt](url)</c>.</param>
public sealed record DocPictureResponse(string Id, string Url);

/// <summary>
/// Pictures in docs: pasted, dropped or imported, kept in the media store like a board's, and put in the text as
/// <c>![alt](/api/docs/{docId}/pictures/{id})</c>. Before these, a picture could only go in as a data: URL in the text itself,
/// which every edit, history entry and backup then carried. A picture belongs to its doc: anyone who can read the doc sees
/// it, and anyone who can edit it adds them. A copy of the doc gets its own (see <see cref="DocCopyEndpoints"/>).
/// </summary>
internal static partial class DocPictureEndpoints
{
    public static IEndpointRouteBuilder MapDocPictureEndpoints(this IEndpointRouteBuilder app)
    {
        var docs = app.MapGroup("/api/docs").WithTags("Docs").RequireAuthorization();
        docs.MapPost("/{docId:guid}/pictures", DocPictures.UploadAsync).Produces<DocPictureResponse>(StatusCodes.Status201Created)
            .WithMetadata(new RequestSizeLimitAttribute(BoardEndpoints.MaxImageBytes + (64 * 1024)))
            .WithSummary("Add a picture to a doc you can edit: PNG, JPEG, WebP or GIF, at most 10 MB, sent as the body. Put the url it returns in the text as ![alt](url)");
        docs.MapGet("/{docId:guid}/pictures/{pictureId}", DocPictures.GetAsync).WithSummary("A picture in a doc");
        return app;
    }
}
