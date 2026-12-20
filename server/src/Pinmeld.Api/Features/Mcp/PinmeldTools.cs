using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Pinmeld.Api.Access;
using Pinmeld.Api.Activity;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Features.Annotations;
using Pinmeld.Api.Features.Diagrams;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Issues;
using Pinmeld.Api.Features.Live;
using Pinmeld.Api.Features.Me;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Api.Features.Projects;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Notifications;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Mcp;

/// <summary>
/// What an MCP client (such as Claude) can do in Pinmeld, as the person who signed it in. Every tool goes through the same
/// handlers and access checks as the app, so it can do exactly what that person's role allows.
/// </summary>
[McpServerToolType]
internal static class PinmeldTools
{
    /// <summary>What every client is told when it connects (Features/Mcp/Instructions.md).</summary>
    public static string Instructions { get; } = EmbeddedText.Read("Pinmeld.Api.Mcp.Instructions.md");

    [McpServerTool(Name = "whoami", ReadOnly = true), Description("The signed-in person and the organisations they belong to, with their role in each.")]
    public static async Task<string> WhoAmI(CurrentUser currentUser, PinmeldDbContext db, FeatureSwitches features, Demo.DemoPolicy demo, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<MeResponse>(await MyAccount.MeAsync(currentUser, db, features, demo, ct)));

    [McpServerTool(Name = "list_projects", ReadOnly = true), Description("Products (projects) in an organisation. Page comments belong to them. myRole is null for products the person can't open yet; they can ask for access in Pinmeld.")]
    public static async Task<string> ListProjects(
        [Description("Organisation id (from whoami)")] Guid orgId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<object>(await ProjectStore.ListAsync(orgId, false, access, db, ct)));

    [McpServerTool(Name = "list_features", ReadOnly = true), Description(
        "A product's features: named parts of it (Checkout in Shop), each with the page addresses that belong to it (urlPatterns, * for any " +
        "characters) and its open comments and docs. New comments go in the feature whose patterns match their page.")]
    public static async Task<string> ListFeatures([Description("Product (project) id")] Guid projectId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<object>(await ProductFeatures.ListAsync(projectId, access, db, ct)));

    [McpServerTool(Name = "list_pages", ReadOnly = true), Description("Web pages in a project that have comments, with open and resolved counts, most recently active first.")]
    public static async Task<string> ListPages([Description("Project id")] Guid projectId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<object>(await LivePages.InProjectAsync(projectId, access, db, ct)));

    [McpServerTool(Name = "recent_activity", ReadOnly = true), Description("Recent activity the person can see, newest first: comments and replies, docs, and (for admins) sign-ins and errors.")]
    public static async Task<string> RecentActivity(
        CurrentUser currentUser, PinmeldDbContext db, FeatureSwitches features, CancellationToken ct,
        [Description("Only one kind: comments, docs, signins or errors")] string? kind = null, [Description("How many, at most 100 (default 30)")] int? limit = null) =>
        ToolResults.ToJson(ToolResults.Value<ActivityResponse>(await ActivityFeed.ListAsync(kind, null, null, Math.Clamp(limit ?? 30, 1, 100), currentUser, db, features, ct)).Items);

    [McpServerTool(Name = "open_vault", Idempotent = true, OpenWorld = false), Description(
        "The person's vault: an organisation only they are ever in, for private notes and drafts that can link to and show what they can see in " +
        "their organisations. Made the first time; after that, the same one. Its id works as orgId in every doc tool.")]
    public static async Task<string> OpenVault(CurrentUser currentUser, PinmeldDbContext db, Auditing.AuditLog audit, TimeProvider clock, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<MyOrganization>(await MyAccount.OpenVaultAsync(currentUser, db, audit, clock, ct)));
}
