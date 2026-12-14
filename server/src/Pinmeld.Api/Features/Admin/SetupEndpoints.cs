using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Pinmeld.Api.Access;
using Pinmeld.Domain.Settings;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Features.Admin;

/// <param name="State">
/// <c>new</c>: nobody has opened setup yet, so the app opens it for the next instance administrator;
/// <c>dismissed</c>: closed before the end; <c>finished</c>: gone through to the end. Either of the last two leaves it to
/// Admin → Setup.
/// </param>
/// <param name="Step">The step it was last on, to carry on from there.</param>
public sealed record SetupStateResponse([property: AllowedValues("new", "dismissed", "finished")] string State, string? Step, DateTime? UpdatedAt);

public sealed record UpdateSetupRequest([property: AllowedValues("dismissed", "finished")] string State, [property: MaxLength(64)] string? Step = null);

/// <summary>
/// The first-run setup guide for instance administrators: the app walks them through the Admin settings one step at a
/// time. The server only remembers whether it's been closed or finished, and where.
/// </summary>
internal static class SetupEndpoints
{
    private sealed record Stored(string State, string? Step);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static RouteGroupBuilder MapAdminSetupEndpoints(this RouteGroupBuilder admin)
    {
        admin.MapGet("/setup", async (PinmeldDbContext db, IOptions<Demo.DemoOptions> demo, CancellationToken ct) =>
        {
            var row = await db.InstanceSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == InstanceSetting.Setup, ct);
            if (row is not null && JsonSerializer.Deserialize<Stored>(row.Value, Json) is { } stored)
            {
                return TypedResults.Ok(new SetupStateResponse(stored.State, stored.Step, row.UpdatedAt));
            }

            // A server that was in use before setup existed, or the demo (which is set up for you), doesn't need it opened.
            var isNew = !demo.Value.Enabled && await db.Users.CountAsync(ct) <= 1;
            return TypedResults.Ok(new SetupStateResponse(isNew ? "new" : "dismissed", null, null));
        }).WithSummary("Whether the setup guide has been closed or finished, and on which step");

        admin.MapPut("/setup", async (UpdateSetupRequest request, PinmeldDbContext db, CurrentUser currentUser, TimeProvider clock, CancellationToken ct) =>
        {
            var row = await db.InstanceSettings.SingleOrDefaultAsync(s => s.Key == InstanceSetting.Setup, ct);
            if (row is null)
            {
                row = new InstanceSetting { Key = InstanceSetting.Setup, Value = "" };
                db.InstanceSettings.Add(row);
            }

            row.Value = JsonSerializer.Serialize(new Stored(request.State, request.Step), Json);
            row.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            row.UpdatedByUserId = currentUser.Id;
            await db.SaveChangesAsync(ct);
            return TypedResults.Ok(new SetupStateResponse(request.State, request.Step, row.UpdatedAt));
        }).WithSummary("Record that the setup guide was closed or finished, and on which step");
        return admin;
    }
}
