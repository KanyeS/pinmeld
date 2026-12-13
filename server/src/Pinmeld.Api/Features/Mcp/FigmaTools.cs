using System.ComponentModel;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Figma;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Sites;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Pinmeld.Api.Features.Mcp;

/// <summary>
/// Figma designs for MCP clients, as the signed-in person: the frames linked to a product, the designs of a page (to compare
/// a build with), a frame's picture, and building a hosted site from a Figma prototype.
/// </summary>
[McpServerToolType]
internal static class FigmaTools
{
    /// <summary>Hidden and refused while Figma is turned off.</summary>
    public static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "list_figma_designs", "page_designs", "read_figma_frame", "import_figma_site",
    };

    /// <summary>Also hidden while hosted sites are turned off.</summary>
    public static readonly HashSet<string> SiteNames = new(StringComparer.Ordinal) { "import_figma_site" };

    [McpServerTool(Name = "list_figma_designs", ReadOnly = true), Description(
        "The Figma files linked to a product, with the frames chosen to show: each frame's id, name, size, the page addresses it's a " +
        "design for, and its address in Figma. Read a frame's picture with read_figma_frame.")]
    public static async Task<string> ListFigmaDesigns(
        [Description("Product id (from list_projects)")] Guid productId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<List<FigmaFileResponse>>(await FigmaEndpoints.ListFilesAsync(productId, access, db, ct)));

    [McpServerTool(Name = "page_designs", ReadOnly = true), Description(
        "The Figma frames that are designs for a page address in a product, best match first, to compare the built page with: " +
        "read a frame's picture with read_figma_frame and the page with the review tools.")]
    public static async Task<string> PageDesigns(
        [Description("Product id (from list_projects)")] Guid productId, [Description("The page's address")] string url,
        AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<List<FigmaDesignResponse>>(await FigmaEndpoints.DesignsAsync(productId, url, access, db, ct)));

    [McpServerTool(Name = "read_figma_frame", ReadOnly = true), Description(
        "A linked Figma frame's picture (rendered by Pinmeld at twice its size, and kept until the file changes), with its name and size.")]
    public static async Task<IEnumerable<ContentBlock>> ReadFigmaFrame(
        [Description("Frame id (from list_figma_designs or page_designs)")] Guid frameId, AccessService access, CurrentUser currentUser, PinmeldDbContext db,
        FigmaService figma, IMediaStore store, CancellationToken ct)
    {
        var frame = await db.FigmaFrames.SingleOrDefaultAsync(f => f.Id == frameId, ct);
        var link = frame is null ? null : await db.FigmaFileLinks.SingleOrDefaultAsync(l => l.Id == frame.FileLinkId, ct);
        if (link is null || !await FigmaEndpoints.CanSeeAsync(access, link, ct))
        {
            throw new McpException("There's no such frame, or it's in a product you can't see.");
        }

        string? key;
        try
        {
            key = await figma.ImageAsync(link, frame!, currentUser.Id, ct) ?? frame!.ImageKey;
        }
        catch (Exception ex) when (ex is FigmaException or FigmaAccountNeededException)
        {
            key = frame!.ImageKey ?? throw new McpException(ex.Message);
        }

        await using var file = key is null ? null : await store.GetAsync(key, null, null, ct);
        if (file is null)
        {
            throw new McpException("Figma couldn't draw this frame.");
        }

        using var bytes = new MemoryStream();
        await file.Content.CopyToAsync(bytes, ct);
        var about = ToolResults.ToJson(new
        {
            frame!.Name, frame.NodeId, File = link.Name, frame.Width, frame.Height, Scale = "the picture is twice the frame's size",
            FigmaUrl = $"{FigmaEndpoints.FileUrl(link.FileKey)}?node-id={Uri.EscapeDataString(frame.NodeId.Replace(':', '-'))}",
        });
        return [new TextContentBlock { Text = about }, ImageContentBlock.FromBytes(bytes.ToArray(), "image/png")];
    }

    [McpServerTool(Name = "import_figma_site", OpenWorld = true), Description(
        "Build a hosted site (create_site, or one from list_sites) from a Figma prototype, as its next version: a page per frame of " +
        "one Figma page, showing the frame with the prototype's links as real links and its text laid over it, so people can click " +
        "through it and comment on it. Give a Figma file's address, or a frame's to start the site there; leave it out to build " +
        "the site again from the file it came from. Answers with the version and what the checks found.")]
    public static async Task<string> ImportFigmaSite(
        [Description("Site id")] Guid siteId, IHttpContextAccessor http, AccessService access, CurrentUser currentUser, PinmeldDbContext db,
        FigmaService figma, FigmaSiteBuilder builder, IMediaStore store, StorageMeter meter, SiteScanner scanner, DocIndexer indexer,
        IOptions<SiteOptions> options, IConfiguration configuration, AuditLog audit, TimeProvider clock, ILogger<FigmaSiteBuilder> logger, CancellationToken ct,
        [Description("The Figma file's or frame's address; omit to build again from the same file")] string? url = null)
    {
        var result = await FigmaSiteEndpoints.ImportAsync(
            siteId, new ImportFigmaSiteRequest(url), http.HttpContext!.Request, access, currentUser, db, figma, builder, store, meter, scanner, indexer,
            options, configuration, audit, clock, logger, ct);
        if (result is Microsoft.AspNetCore.Http.HttpResults.UnprocessableEntity<SiteUploadResponse> { Value: { } refused })
        {
            throw new McpException("The checks refused the build: " + string.Join(" ", refused.Findings.Select(f => f.Title)));
        }

        return ToolResults.ToJson(ToolResults.Value<SiteUploadResponse>(result));
    }
}
