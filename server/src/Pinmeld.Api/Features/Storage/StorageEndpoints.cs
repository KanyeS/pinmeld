using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Storage;

/// <param name="TotalBytes">The most the whole server may store; null for no cap.</param>
/// <param name="DefaultOrgBytes">The most each organisation may store unless it has its own cap; null for no cap.</param>
/// <param name="WarnPercent">Warn administrators from this share of a cap (1–100).</param>
public sealed record UpdateStorageLimitsRequest(long? TotalBytes, long? DefaultOrgBytes, int WarnPercent = 80);

/// <param name="LimitBytes">The organisation's own cap; null to use the default for organisations.</param>
public sealed record UpdateOrganizationStorageLimitRequest(long? LimitBytes);

/// <summary>
/// The Storage page: what's stored and the caps on it, and deleting things to free space, always after a preview of what will
/// be lost. Instance administrators see the whole server and set caps; an organisation's admins see and clean up their own.
/// </summary>
internal static class StorageEndpoints
{
    /// <summary>The answer to an upload past a cap.</summary>
    public static IResult Full(string detail) =>
        TypedResults.Problem(statusCode: StatusCodes.Status507InsufficientStorage, title: "Storage is full", detail: detail);

    public static IServiceCollection AddPinmeldStorage(this IServiceCollection services)
    {
        services.AddOptions<StorageOptions>().BindConfiguration(StorageOptions.SectionName);
        services.AddSingleton<StorageMeter>();
        services.AddScoped<StorageCleanup>();
        services.AddHostedService<StorageBackfill>();
        return services;
    }

    /// <summary>Mapped under the admin-only group.</summary>
    public static RouteGroupBuilder MapAdminStorageEndpoints(this RouteGroupBuilder admin)
    {
        var instance = new StorageScope(null);
        admin.MapGet("/storage", (StorageCleanup cleanup, CancellationToken ct) => cleanup.OverviewAsync(instance, ct))
            .WithSummary("What the whole server stores, by kind and by organisation, and its caps");
        admin.MapGet("/storage/items", async (string category, int? offset, StorageCleanup cleanup, CancellationToken ct) =>
                await cleanup.ItemsAsync(instance, category, offset ?? 0, ct) is { } items ? Results.Ok(items) : Results.NotFound())
            .Produces<StorageItemsResponse>().WithSummary("The biggest things of a kind (category), largest first, 50 at a time");
        admin.MapPost("/storage/preview", (StoragePreviewRequest request, StorageCleanup cleanup, CancellationToken ct) => cleanup.PreviewAsync(instance, request.ItemIds ?? [], ct))
            .Produces<StoragePreviewResponse>().WithSummary("What deleting these would delete and what people would notice. Deletes nothing.");
        admin.MapPost("/storage/delete", (StorageDeleteRequest request, StorageCleanup cleanup, CancellationToken ct) => cleanup.DeleteAsync(instance, request, ct))
            .Produces<StorageDeletedResponse>().WithSummary("Permanently delete what a preview showed. Refused (409) if anything about it changed since.");

        admin.MapPut("/storage/limits", async (UpdateStorageLimitsRequest request, StorageMeter meter, StorageCleanup cleanup, CurrentUser currentUser,
            PinmeldDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            if (request.TotalBytes is < 0 || request.DefaultOrgBytes is < 0 || request.WarnPercent is < 1 or > 100)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Caps can't be negative, and the warning level is a percentage from 1 to 100.");
            }

            audit.Record(AuditActions.StorageLimitsChanged, null, "instance", (string?)null, new { request.TotalBytes, request.DefaultOrgBytes, request.WarnPercent });
            await meter.SaveLimitsAsync(request.TotalBytes, request.DefaultOrgBytes, request.WarnPercent, db, currentUser.Id, ct);
            meter.Invalidate();
            return Results.Ok(await cleanup.OverviewAsync(instance, ct));
        }).Produces<StorageOverviewResponse>().WithSummary("Set the whole server's cap and the default cap for organisations. Uploads past a cap are refused.");

        admin.MapPut("/storage/orgs/{orgId:guid}/limit", async (Guid orgId, UpdateOrganizationStorageLimitRequest request, StorageMeter meter,
            PinmeldDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            if (request.LimitBytes is < 0)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "A cap can't be negative.");
            }

            var org = await db.Organizations.SingleOrDefaultAsync(o => o.Id == orgId, ct);
            if (org is null)
            {
                return Results.NotFound();
            }

            org.StorageLimitBytes = request.LimitBytes is > 0 ? request.LimitBytes : null;
            audit.Record(AuditActions.StorageLimitsChanged, orgId, "organization", orgId, new { request.LimitBytes });
            await db.SaveChangesAsync(ct);
            meter.Invalidate();
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent).WithSummary("Set an organisation's own cap, or clear it (null) to use the default for organisations");
        return admin;
    }

    public static IEndpointRouteBuilder MapStorageEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/storage/warnings", async (CurrentUser currentUser, PinmeldDbContext db, StorageMeter meter, CancellationToken ct) =>
        {
            var user = await currentUser.GetAsync(ct);
            if (user is null)
            {
                return TypedResults.Ok(new List<StorageWarningResponse>());
            }

            var adminOf = await db.OrganizationMembers.AsNoTracking().Where(m => m.UserId == user.Id && (m.Role == Role.Admin || m.Role == Role.Owner)).Select(m => m.OrganizationId).ToListAsync(ct);
            return TypedResults.Ok(await meter.WarningsAsync(user.IsSystemAdmin, adminOf, ct));
        }).WithTags("Storage").RequireAuthorization()
            .WithSummary("Storage caps that are nearly or fully used, among those the caller looks after (instance administrators: all of them; an organisation's admins: theirs)");

        var org = app.MapGroup("/api/orgs/{orgId:guid}/storage").WithTags("Storage").RequireAuthorization()
            .AddEndpointFilter(async (context, next) =>
            {
                var orgId = Guid.TryParse(context.HttpContext.Request.RouteValues["orgId"]?.ToString(), out var id) ? id : Guid.Empty;
                var access = context.HttpContext.RequestServices.GetRequiredService<AccessService>();
                var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageStorage, context.HttpContext.RequestAborted);
                return check.IsAllowed ? await next(context) : check.Denied;
            });

        org.MapGet("", (Guid orgId, StorageCleanup cleanup, CancellationToken ct) => cleanup.OverviewAsync(new StorageScope(orgId), ct))
            .WithSummary("What the organisation stores, by kind and by product, and its cap (Admin and above)");
        org.MapGet("/items", async (Guid orgId, string category, int? offset, StorageCleanup cleanup, CancellationToken ct) =>
                await cleanup.ItemsAsync(new StorageScope(orgId), category, offset ?? 0, ct) is { } items ? Results.Ok(items) : Results.NotFound())
            .Produces<StorageItemsResponse>().WithSummary("The organisation's biggest things of a kind (category), largest first, 50 at a time");
        org.MapPost("/preview", (Guid orgId, StoragePreviewRequest request, StorageCleanup cleanup, CancellationToken ct) =>
                cleanup.PreviewAsync(new StorageScope(orgId), request.ItemIds ?? [], ct))
            .Produces<StoragePreviewResponse>().WithSummary("What deleting these would delete and what people would notice. Deletes nothing.");
        org.MapPost("/delete", (Guid orgId, StorageDeleteRequest request, StorageCleanup cleanup, CancellationToken ct) =>
                cleanup.DeleteAsync(new StorageScope(orgId), request, ct))
            .Produces<StorageDeletedResponse>().WithSummary("Permanently delete what a preview showed. Refused (409) if anything about it changed since.");
        return app;
    }
}
