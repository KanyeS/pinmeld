using System.Text.Json;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Settings;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Appearance;

/// <param name="Accent">The apps' accent colour (<c>#rrggbb</c>); null for the built-in violet.</param>
/// <param name="Docs">The instance's default docs look; null for the built-in one.</param>
public sealed record AppearanceResponse(string? Accent, DocTheme? Docs);

/// <param name="Accent">The apps' accent colour (<c>#rrggbb</c>); null or blank for the built-in violet.</param>
/// <param name="Docs">The default docs look for organisations that don't set their own; null for the built-in one.</param>
public sealed record UpdateAppearanceRequest(string? Accent, DocTheme? Docs);

/// <param name="Theme">The organisation's own docs look; null when it uses the instance's. What it leaves out is the instance's.</param>
public sealed record DocThemeResponse(DocTheme? Theme);

/// <param name="Theme">The organisation's own docs look; null to use the instance's.</param>
public sealed record UpdateDocThemeRequest(DocTheme? Theme);

/// <summary>
/// How things look: instance administrators choose the apps' accent colour and the default docs look (picker colours, and
/// icons and colours per kind); each organisation's admins can give their docs their own look on top.
/// </summary>
internal static class AppearanceEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapAppearanceEndpoints(this IEndpointRouteBuilder app)
    {
        // Anyone, signed in or not: the sign-in page takes the accent colour too.
        app.MapGet("/api/appearance", async (PinmeldDbContext db, CancellationToken ct) => TypedResults.Ok(await ReadAsync(db, ct)))
            .WithTags("Appearance").AllowAnonymous().WithSummary("The apps' accent colour and the instance's default docs look");

        var org = app.MapGroup("/api/orgs/{orgId:guid}/doc-theme").WithTags("Appearance").RequireAuthorization();
        org.MapGet("", async (Guid orgId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        {
            var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
            if (!check.IsAllowed)
            {
                return check.Denied!;
            }

            var theme = await db.Organizations.AsNoTracking().Where(o => o.Id == orgId).Select(o => o.DocTheme).SingleAsync(ct);
            return TypedResults.Ok(new DocThemeResponse(theme));
        }).Produces<DocThemeResponse>().WithSummary("The organisation's own docs look (members); what it leaves out comes from /api/appearance");

        org.MapPut("", async (Guid orgId, UpdateDocThemeRequest request, AccessService access, PinmeldDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageMembers, ct);
            if (!check.IsAllowed)
            {
                return check.Denied!;
            }

            var theme = DocTheme.Normalize(request.Theme, out var error);
            if (error is not null)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: error);
            }

            var organization = await db.Organizations.SingleAsync(o => o.Id == orgId, ct);
            organization.DocTheme = theme;
            audit.Record(AuditActions.DocThemeChanged, orgId, "organization", orgId, new { theme });
            await db.SaveChangesAsync(ct);
            return TypedResults.Ok(new DocThemeResponse(theme));
        }).Produces<DocThemeResponse>().WithSummary("Set the organisation's own docs look, or clear it (null) to use the instance's (Admin and above)");
        return app;
    }

    /// <summary>Mapped under the admin-only group.</summary>
    public static RouteGroupBuilder MapAdminAppearanceEndpoints(this RouteGroupBuilder admin)
    {
        admin.MapPut("/appearance", async (UpdateAppearanceRequest request, CurrentUser currentUser, PinmeldDbContext db, AuditLog audit,
            TimeProvider clock, CancellationToken ct) =>
        {
            var accent = DocAppearance.NormalizeColor(request.Accent, out var error);
            var docs = error is null ? DocTheme.Normalize(request.Docs, out error) : null;
            if (error is not null)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: error);
            }

            var saved = new AppearanceResponse(accent, docs);
            var setting = await db.InstanceSettings.SingleOrDefaultAsync(s => s.Key == InstanceSetting.Appearance, ct);
            if (setting is null)
            {
                setting = new InstanceSetting { Key = InstanceSetting.Appearance, Value = "" };
                db.InstanceSettings.Add(setting);
            }

            setting.Value = JsonSerializer.Serialize(saved, Json);
            setting.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            setting.UpdatedByUserId = currentUser.Id;
            audit.Record(AuditActions.AppearanceChanged, null, "instance", (string?)null, saved);
            await db.SaveChangesAsync(ct);
            return TypedResults.Ok(saved);
        }).Produces<AppearanceResponse>().WithSummary("Set the apps' accent colour and the default docs look for organisations that don't set their own");
        return admin;
    }

    private static async Task<AppearanceResponse> ReadAsync(PinmeldDbContext db, CancellationToken ct)
    {
        var row = await db.InstanceSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == InstanceSetting.Appearance, ct);
        return row is null || row.Value.Length == 0
            ? new AppearanceResponse(null, null)
            : JsonSerializer.Deserialize<AppearanceResponse>(row.Value, Json) ?? new AppearanceResponse(null, null);
    }
}
