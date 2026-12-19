using System.Text.Json;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Demo;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.DataSources;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Features.DataSources;

public sealed record SettingFieldResponse(string Name, string Label, bool Secret, bool Required, string? Placeholder, string? Help, bool Multiline);

/// <param name="ThisServerUrl">For instance administrators, on Prometheus: the address of the Prometheus watching this server, if it has one.</param>
public sealed record DataSourceKindResponse(string Kind, string Name, IReadOnlyList<SettingFieldResponse> Fields, bool RawQueryNeedsAdmin, int CacheSeconds, string? ThisServerUrl = null);

/// <summary>Which doc spaces can chart a source: the General space and products.</summary>
public sealed record DataSourceSpaces(bool General, IReadOnlyList<Guid> ProjectIds);

/// <param name="Settings">What isn't secret (an address...).</param>
/// <param name="SecretsSet">Which secrets are saved. Their values are never sent back.</param>
public sealed record DataSourceResponse(
    Guid Id, string Kind, string Name, IReadOnlyDictionary<string, string> Settings, IReadOnlyList<string> SecretsSet, DataSourceSpaces Spaces,
    DateTime CreatedAt, DateTime? LastSuccessAt, DateTime? LastErrorAt, string? LastError);

/// <param name="Secrets">Secrets by name.</param>
public sealed record CreateDataSourceRequest(string Kind, string Name, Dictionary<string, string>? Settings, Dictionary<string, string>? Secrets, DataSourceSpaces? Spaces);

/// <param name="Settings">Replaces all the settings, if given.</param>
/// <param name="Secrets">Secrets to change: a value sets it, an empty string removes it; those left out stay as they are.</param>
public sealed record UpdateDataSourceRequest(string? Name, Dictionary<string, string>? Settings, Dictionary<string, string>? Secrets);

public sealed record DataSourceTestResponse(bool Ok, string? Error);

/// <summary>A source the people of a space can chart.</summary>
public sealed record UsableDataSourceResponse(Guid Id, string Kind, string KindName, string Name, bool RawQueryNeedsAdmin);

public sealed record CatalogResponse(IReadOnlyList<CatalogEntry> Entries, bool Truncated);

/// <summary>
/// Data sources: connections an organisation's Admins set up (Prometheus...) and share with doc spaces, whose people chart
/// them as metrics (<see cref="MetricEndpoints"/>). Secrets are written, never read back.
/// </summary>
internal static class DataSourceEndpoints
{
    public static IEndpointRouteBuilder MapDataSourceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/orgs/{orgId:guid}/data-sources").WithTags("Data sources").RequireAuthorization();
        group.MapGet("/kinds", KindsAsync).Produces<List<DataSourceKindResponse>>().WithSummary("The kinds of data source this server can connect, and what each needs");
        group.MapGet("/", ListAsync).Produces<List<DataSourceResponse>>().WithSummary("The organisation's data sources (organisation Admins)");
        group.MapPost("/", CreateAsync).Produces<DataSourceResponse>(StatusCodes.Status201Created).WithSummary("Connect a data source");
        group.MapPatch("/{id:guid}", UpdateAsync).Produces<DataSourceResponse>().WithSummary("Rename a data source, or change its settings or secrets");
        group.MapDelete("/{id:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent).WithSummary("Remove a data source and the metrics on it");
        group.MapPost("/{id:guid}/test", TestAsync).Produces<DataSourceTestResponse>().WithSummary("Check the data source can be reached with its settings");
        group.MapPut("/{id:guid}/spaces", SetSpacesAsync).Produces<DataSourceResponse>().WithSummary("Choose which doc spaces can chart the data source");
        group.MapGet("/usable", UsableAsync).Produces<List<UsableDataSourceResponse>>().WithSummary("The data sources a doc space can chart: ?projectId= (none for General)");
        group.MapGet("/{id:guid}/catalog", CatalogAsync).Produces<CatalogResponse>().WithSummary("What can be queried on a data source, for the query builder: ?projectId=&search=");
        return app;
    }

    private static async Task<IResult> KindsAsync(
        Guid orgId, AccessService access, CurrentUser currentUser, MetricQueryService queries, IOptions<DataSourceOptions> options, DemoPolicy demo, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var self = options.Value.SelfPrometheusUrl.Trim() is { Length: > 0 } url && (await currentUser.GetAsync(ct))?.IsSystemAdmin == true ? url : null;
        return TypedResults.Ok(queries.Adapters
            .Where(a => !demo.Enabled || a.Kind == DataSourceKinds.Sample)
            .OrderBy(a => a.Kind == DataSourceKinds.Sample ? 1 : 0).ThenBy(a => a.DisplayName)
            .Select(a => new DataSourceKindResponse(a.Kind, a.DisplayName, [.. a.Fields.Select(f => new SettingFieldResponse(f.Name, f.Label, f.Secret, f.Required, f.Placeholder, f.Help, f.Multiline))],
                a.RawQueryNeedsAdmin, (int)a.CacheFor.TotalSeconds, a.Kind == DataSourceKinds.Prometheus ? self : null))
            .ToList());
    }

    private static async Task<IResult> ListAsync(Guid orgId, AccessService access, PinmeldDbContext db, DataSourceSecrets secrets, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var sources = await db.DataSources.AsNoTracking().Where(s => s.OrganizationId == orgId).OrderBy(s => s.CreatedAt).ToListAsync(ct);
        var ids = sources.Select(s => s.Id).ToList();
        var shares = await db.DataSourceShares.AsNoTracking().Where(s => ids.Contains(s.DataSourceId)).ToListAsync(ct);
        return TypedResults.Ok(sources.Select(s => ToResponse(s, shares, secrets)).ToList());
    }

    private static async Task<IResult> CreateAsync(
        Guid orgId, CreateDataSourceRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, MetricQueryService queries,
        DataSourceSecrets secrets, IOptions<DataSourceOptions> options, DemoPolicy demo, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (queries.Adapter(request.Kind) is not { } adapter)
        {
            return Invalid("kind", $"Choose one of {string.Join(", ", queries.Adapters.Select(a => a.Kind))}.");
        }

        if (demo.Enabled && adapter.Kind != DataSourceKinds.Sample)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: DemoPolicy.DataSourcesRefused);
        }

        var name = (request.Name ?? "").Trim();
        if (demo.Enabled)
        {
            demo.CheckText(name);
        }

        if (name.Length is 0 or > 100)
        {
            return Invalid("name", "Give it a name of up to 100 characters.");
        }

        var (settings, secretValues, errors) = Split(adapter, request.Settings, request.Secrets, []);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors.ToDictionary(e => e.Key, e => new[] { e.Value }));
        }

        if (await ThisServerRefusedAsync(adapter.Kind, settings, currentUser, options.Value, ct) is { } refused)
        {
            return refused;
        }

        var spaces = request.Spaces ?? new DataSourceSpaces(false, []);
        if (await BadSpaceAsync(db, orgId, spaces, ct) is { } bad)
        {
            return bad;
        }

        var source = new DataSource
        {
            OrganizationId = orgId,
            Kind = adapter.Kind,
            Name = name,
            SettingsJson = JsonSerializer.Serialize(settings),
            ProtectedSecrets = secrets.Protect(secretValues),
            CreatedByUserId = currentUser.Id!.Value,
            CreatedAt = queries.Now,
        };
        db.DataSources.Add(source);
        var shares = SharesFor(source.Id, spaces);
        db.DataSourceShares.AddRange(shares);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/orgs/{orgId}/data-sources/{source.Id}", ToResponse(source, shares, secrets));
    }

    private static async Task<IResult> UpdateAsync(
        Guid orgId, Guid id, UpdateDataSourceRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, MetricQueryService queries,
        DataSourceSecrets secrets, IOptions<DataSourceOptions> options, DemoPolicy demo, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var source = await db.DataSources.SingleOrDefaultAsync(s => s.Id == id && s.OrganizationId == orgId, ct);
        if (source is null)
        {
            return TypedResults.NotFound();
        }

        if (request.Name is { } newName)
        {
            newName = newName.Trim();
            if (demo.Enabled)
            {
                demo.CheckText(newName);
            }

            if (newName.Length is 0 or > 100)
            {
                return Invalid("name", "Give it a name of up to 100 characters.");
            }

            source.Name = newName;
        }

        if (request.Settings is not null || request.Secrets is not null)
        {
            if (queries.Adapter(source.Kind) is not { } adapter)
            {
                return Invalid("kind", "This server doesn't know that kind of data source any more.");
            }

            var current = secrets.Unprotect(source.ProtectedSecrets);
            var currentSettings = JsonSerializer.Deserialize<Dictionary<string, string>>(source.SettingsJson) ?? [];
            var (settings, secretValues, errors) = Split(adapter, request.Settings ?? currentSettings, request.Secrets, current);
            if (errors.Count > 0)
            {
                return TypedResults.ValidationProblem(errors.ToDictionary(e => e.Key, e => new[] { e.Value }));
            }

            if (await ThisServerRefusedAsync(adapter.Kind, settings, currentUser, options.Value, ct) is { } refused)
            {
                return refused;
            }

            source.SettingsJson = JsonSerializer.Serialize(settings);
            source.ProtectedSecrets = secrets.Protect(secretValues);
            source.LastError = null;
            source.LastErrorAt = null;

            // Its schema map may be of another database now: it's read again when next opened (or by the daily reads).
            await db.DataSourceSchemas.Where(s => s.DataSourceId == id)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.ReadAt, (DateTime?)null).SetProperty(s => s.LastErrorAt, (DateTime?)null), ct);
            queries.ForgetSchema(id);
        }

        await db.SaveChangesAsync(ct);
        var shares = await db.DataSourceShares.AsNoTracking().Where(s => s.DataSourceId == id).ToListAsync(ct);
        return TypedResults.Ok(ToResponse(source, shares, secrets));
    }

    private static async Task<IResult> DeleteAsync(Guid orgId, Guid id, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var deleted = await db.DataSources.Where(s => s.Id == id && s.OrganizationId == orgId).ExecuteDeleteAsync(ct);
        return deleted == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
    }

    private static async Task<IResult> TestAsync(Guid orgId, Guid id, AccessService access, PinmeldDbContext db, MetricQueryService queries, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var source = await db.DataSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id && s.OrganizationId == orgId, ct);
        if (source is null)
        {
            return TypedResults.NotFound();
        }

        var error = await queries.TestAsync(source, ct);
        return TypedResults.Ok(new DataSourceTestResponse(error is null, error));
    }

    private static async Task<IResult> SetSpacesAsync(
        Guid orgId, Guid id, DataSourceSpaces request, AccessService access, PinmeldDbContext db, DataSourceSecrets secrets, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var source = await db.DataSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id && s.OrganizationId == orgId, ct);
        if (source is null)
        {
            return TypedResults.NotFound();
        }

        if (await BadSpaceAsync(db, orgId, request, ct) is { } bad)
        {
            return bad;
        }

        await db.DataSourceShares.Where(s => s.DataSourceId == id).ExecuteDeleteAsync(ct);
        var shares = SharesFor(id, request);
        db.DataSourceShares.AddRange(shares);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(ToResponse(source, shares, secrets));
    }

    internal static async Task<IResult> UsableAsync(Guid orgId, Guid? projectId, AccessService access, PinmeldDbContext db, MetricQueryService queries, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), projectId.AsProduct(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var sources = await db.DataSources.AsNoTracking()
            .Where(s => s.OrganizationId == orgId && db.DataSourceShares.Any(x => x.DataSourceId == s.Id && x.ProjectId == projectId))
            .OrderBy(s => s.Name).ToListAsync(ct);
        return TypedResults.Ok(sources.Where(s => queries.Adapter(s.Kind) is not null).Select(s =>
        {
            var adapter = queries.Adapter(s.Kind)!;
            return new UsableDataSourceResponse(s.Id, s.Kind, adapter.DisplayName, s.Name, adapter.RawQueryNeedsAdmin);
        }).ToList());
    }

    private static async Task<IResult> CatalogAsync(
        Guid orgId, Guid id, Guid? projectId, string? search, AccessService access, PinmeldDbContext db, MetricQueryService queries, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), projectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (await UsableSourceAsync(db, orgId, projectId, id, ct) is not { } source)
        {
            return TypedResults.NotFound();
        }

        try
        {
            var catalog = await queries.DescribeAsync(source, search, ct);
            return TypedResults.Ok(new CatalogResponse(catalog.Entries, catalog.Truncated));
        }
        catch (DataSourceException ex)
        {
            return SourceFailed(ex);
        }
    }

    /* ------------------------------------------------------------------ shared */

    /// <summary>A source of the organisation that's shared with the space, or null.</summary>
    public static Task<DataSource?> UsableSourceAsync(PinmeldDbContext db, Guid orgId, Guid? projectId, Guid sourceId, CancellationToken ct) =>
        db.DataSources.AsNoTracking().SingleOrDefaultAsync(
            s => s.Id == sourceId && s.OrganizationId == orgId && db.DataSourceShares.Any(x => x.DataSourceId == s.Id && x.ProjectId == projectId), ct);

    public static IResult SourceFailed(DataSourceException ex) =>
        TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: ex.Message);

    public static IResult Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    /// <summary>Splits what was sent into settings and secrets by the kind's fields, merging secrets with those saved.</summary>
    private static (Dictionary<string, string> Settings, Dictionary<string, string> Secrets, Dictionary<string, string> Errors) Split(
        IDataSourceAdapter adapter, IReadOnlyDictionary<string, string>? settings, IReadOnlyDictionary<string, string>? secrets, Dictionary<string, string> current)
    {
        var plain = new Dictionary<string, string>(StringComparer.Ordinal);
        var hidden = new Dictionary<string, string>(current, StringComparer.Ordinal);
        foreach (var field in adapter.Fields)
        {
            if (field.Secret)
            {
                if (secrets?.TryGetValue(field.Name, out var value) == true)
                {
                    if (string.IsNullOrEmpty(value))
                    {
                        hidden.Remove(field.Name);
                    }
                    else
                    {
                        hidden[field.Name] = value.Trim();
                    }
                }
            }
            else if (settings?.GetValueOrDefault(field.Name)?.Trim() is { Length: > 0 } value)
            {
                plain[field.Name] = value.Length > 2000 ? value[..2000] : value;
            }
        }

        foreach (var name in hidden.Keys.Where(k => !adapter.Fields.Any(f => f.Secret && f.Name == k)).ToList())
        {
            hidden.Remove(name);
        }

        var errors = new Dictionary<string, string>(adapter.Validate(plain));
        var given = (secrets ?? new Dictionary<string, string>()).Where(s => !string.IsNullOrEmpty(s.Value) && adapter.Fields.Any(f => f.Secret && f.Name == s.Key))
            .ToDictionary(s => s.Key, s => s.Value.Trim(), StringComparer.Ordinal);
        foreach (var (field, message) in adapter.ValidateSecrets(given))
        {
            errors.TryAdd(field, message);
        }

        foreach (var field in adapter.Fields.Where(f => f.Required))
        {
            if (!(field.Secret ? hidden.ContainsKey(field.Name) : plain.ContainsKey(field.Name)))
            {
                errors.TryAdd(field.Name, $"{field.Label} is needed.");
            }
        }

        return (plain, hidden, errors);
    }

    /// <summary>
    /// The Prometheus watching this server sees how it's used across every organisation: only instance administrators
    /// connect it (and so let an organisation chart it).
    /// </summary>
    private static async Task<IResult?> ThisServerRefusedAsync(
        string kind, IReadOnlyDictionary<string, string> settings, CurrentUser currentUser, DataSourceOptions options, CancellationToken ct) =>
        kind == DataSourceKinds.Prometheus && options.IsSelfPrometheus(settings.GetValueOrDefault("url"))
            && (await currentUser.GetAsync(ct))?.IsSystemAdmin != true
            ? TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Only instance administrators can connect this server's own Prometheus.")
            : null;

    private static async Task<IResult?> BadSpaceAsync(PinmeldDbContext db, Guid orgId, DataSourceSpaces spaces, CancellationToken ct)
    {
        var ids = (spaces.ProjectIds ?? []).Distinct().ToList(); // null when a request leaves it out: no products
        var found = await db.Projects.CountAsync(p => ids.Contains(p.Id) && p.OrganizationId == orgId, ct);
        return found == ids.Count ? null : Invalid("projectIds", "Choose products of this organisation.");
    }

    private static List<DataSourceShare> SharesFor(Guid sourceId, DataSourceSpaces spaces) =>
    [
        .. spaces.General ? [new DataSourceShare { DataSourceId = sourceId, ProjectId = null }] : Array.Empty<DataSourceShare>(),
        .. (spaces.ProjectIds ?? []).Distinct().Select(p => new DataSourceShare { DataSourceId = sourceId, ProjectId = p }),
    ];

    private static DataSourceResponse ToResponse(DataSource s, IEnumerable<DataSourceShare> shares, DataSourceSecrets secrets)
    {
        var mine = shares.Where(x => x.DataSourceId == s.Id).ToList();
        return new DataSourceResponse(
            s.Id, s.Kind, s.Name, JsonSerializer.Deserialize<Dictionary<string, string>>(s.SettingsJson) ?? [],
            [.. secrets.Unprotect(s.ProtectedSecrets).Keys.Order(StringComparer.Ordinal)],
            new DataSourceSpaces(mine.Any(x => x.ProjectId is null), [.. mine.Select(x => x.ProjectId).OfType<Guid>()]),
            s.CreatedAt, s.LastSuccessAt, s.LastErrorAt, s.LastError);
    }
}
