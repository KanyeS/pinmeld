using System.ComponentModel;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Sites;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Pinmeld.Api.Features.Mcp;

/// <summary>
/// Hosted prototype sites for MCP clients: make one, upload a build to it, and see what the checks found, as the signed-in
/// person. The MCP server can't read the person's files, so uploads go from their terminal with a one-off token
/// (<see cref="GetSiteUploadUrl"/>): the build never passes through the assistant.
/// </summary>
[McpServerToolType]
internal static class SiteTools
{
    /// <summary>Hidden and refused while hosted sites (or docs) are turned off.</summary>
    public static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "list_sites", "create_site", "read_site", "set_site_description", "get_site_upload_url",
    };

    [McpServerTool(Name = "list_sites", ReadOnly = true), Description(
        "Hosted prototype sites the person can see, in every organisation: id, title, description, address, live version, what the " +
        "checks found in it, and open and resolved comments on it.")]
    public static async Task<string> ListSites(IHttpContextAccessor http, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var origin = Auth.McpResource.Origin(http.HttpContext!.Request);
        var sites = ToolResults.Value<List<HostedSiteSummaryResponse>>(await SiteEndpoints.ListAsync(currentUser, db, ct));
        return ToolResults.ToJson(sites.Select(s => s with { Url = origin + s.Url }));
    }

    [McpServerTool(Name = "create_site", OpenWorld = false), Description(
        "Create a hosted site in an organisation, to upload a built prototype to and let people comment on it. Then upload the build " +
        "with get_site_upload_url. Reuse an existing site (list_sites) for a new version of the same prototype: its address stays " +
        "the same, so comments stay on it.")]
    public static async Task<string> CreateSite(
        [Description("Organisation id (from whoami)")] Guid orgId, [Description("Title, e.g. \"Checkout prototype\"")] string title, IHttpContextAccessor http,
        DocCreator docs, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, TimeProvider clock, CancellationToken ct,
        [Description("Folder path; empty for the top level")] string? folder = null,
        [Description("What the prototype is and what people should look at (plain text, at most 2000 characters)")] string? description = null,
        [Description("Product id (from list_projects) whose space it goes in, so only people with access to that product see it; omit for the organisation's General space")] Guid? productId = null)
    {
        var created = ToolResults.Value<DocSummaryResponse>(
            await docs.CreateAsync(orgId, new CreateDocRequest(folder, title, DocKinds.Site, ProjectId: productId), ct));
        var site = string.IsNullOrWhiteSpace(description)
            ? ToolResults.Value<SiteResponse>(await SiteEndpoints.GetAsync(created.Id, access, db, ct))
            : ToolResults.Value<SiteResponse>(await SiteEndpoints.SetDescriptionAsync(created.Id, new SiteDescriptionRequest(description), access, currentUser, db, indexer, clock, ct));
        return ToolResults.ToJson(new { created.Id, created.Folder, created.Title, Url = Auth.McpResource.Origin(http.HttpContext!.Request) + site.Url, site.Description });
    }

    [McpServerTool(Name = "read_site", ReadOnly = true), Description(
        "A hosted site: its address, description, live version, and every kept version (the newest three) with what the checks at " +
        "upload found (refused, blocked, warnings).")]
    public static async Task<string> ReadSite([Description("Site id")] Guid siteId, IHttpContextAccessor http, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var site = ToolResults.Value<SiteResponse>(await SiteEndpoints.GetAsync(siteId, access, db, ct));
        return ToolResults.ToJson(site with { Url = Auth.McpResource.Origin(http.HttpContext!.Request) + site.Url });
    }

    [McpServerTool(Name = "set_site_description", OpenWorld = false), Description(
        "Say what a hosted site is, for the list of sites and the warning people see before it opens (plain text, at most 2000 characters).")]
    public static async Task<string> SetSiteDescription(
        [Description("Site id")] Guid siteId, [Description("The description; empty to clear it")] string description,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, TimeProvider clock, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<SiteResponse>(
            await SiteEndpoints.SetDescriptionAsync(siteId, new SiteDescriptionRequest(description), access, currentUser, db, indexer, clock, ct)).Description);

    [McpServerTool(Name = "get_site_upload_url", OpenWorld = false), Description(
        "A one-off way to upload a new version of a hosted site from the person's terminal, as them: an address, a token (valid 15 " +
        "minutes, for this site only) and a curl command. This server can't read their files, so: build the prototype (e.g. npm run build), " +
        "zip the build folder's contents with index.html at the top (e.g. cd dist && zip -qr ../site.zip .), then run the command next " +
        "to site.zip. Its answer is the new version and what the checks found; a 422 means it was refused, with the reasons. " +
        "The site must run as plain static files with no backend of its own. Don't put the token in files or commits.")]
    public static async Task<string> GetSiteUploadUrl(
        [Description("Site id")] Guid siteId, IHttpContextAccessor http, AccessService access, CurrentUser currentUser, PinmeldDbContext db, SiteUploadTokens tokens, CancellationToken ct) =>
        ToolResults.ToJson(await SiteEndpoints.TicketAsync(siteId, http.HttpContext!.Request, access, currentUser, db, tokens, ct));
}
