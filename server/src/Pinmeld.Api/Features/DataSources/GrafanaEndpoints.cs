using System.Text.Json;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Features.DataSources.Adapters;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.DataSources;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.DataSources;

public sealed record GrafanaDashboardResponse(string Uid, string Title, string? Folder);

/// <param name="ProjectId">The product whose space the board and its charts go in; none for General.</param>
/// <param name="Folder">The folder for the board; none for the top level.</param>
public sealed record ImportGrafanaRequest(Guid? ProjectId, string? Folder);

/// <param name="Charts">How many panels became charts (each a new metric in the space).</param>
/// <param name="Skipped">Panels that weren't imported, and why.</param>
public sealed record ImportGrafanaResponse(Guid BoardId, string Title, string Folder, int Charts, IReadOnlyList<string> Skipped);

/// <summary>
/// Grafana dashboards as boards: list a Grafana source's dashboards, and import one into a doc space, where each panel
/// becomes a metric (queried through Grafana, as the panel was) and a chart card in the panel's place.
/// </summary>
internal static class GrafanaEndpoints
{
    private const string NoteColor = "#fef3c7";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public static IEndpointRouteBuilder MapGrafanaEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/orgs/{orgId:guid}/data-sources/{id:guid}/dashboards").WithTags("Data sources").RequireAuthorization();
        group.MapGet("/", ListAsync).Produces<List<GrafanaDashboardResponse>>().WithSummary("A Grafana source's dashboards, to import: ?projectId=&search=");
        group.MapPost("/{uid}/import", ImportAsync).Produces<ImportGrafanaResponse>(StatusCodes.Status201Created)
            .WithSummary("Make a board of a Grafana dashboard's panels, each a chart in the doc space");
        return app;
    }

    private static async Task<IResult> ListAsync(
        Guid orgId, Guid id, Guid? projectId, string? search, AccessService access, PinmeldDbContext db, MetricQueryService queries, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), projectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (await GrafanaSourceAsync(db, orgId, projectId, id, ct) is not { } source)
        {
            return TypedResults.NotFound();
        }

        try
        {
            using var timeout = Within(ct);
            var dashboards = await GrafanaAdapter.DashboardsAsync(queries.Context(source), search, timeout.Token);
            return TypedResults.Ok(dashboards.Select(d => new GrafanaDashboardResponse(d.Uid, d.Title, d.Folder)).ToList());
        }
        catch (DataSourceException ex)
        {
            return DataSourceEndpoints.SourceFailed(ex);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return DataSourceEndpoints.SourceFailed(new DataSourceException("Grafana took too long to answer."));
        }
    }

    private static async Task<IResult> ImportAsync(
        Guid orgId, Guid id, string uid, ImportGrafanaRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db,
        MetricQueryService queries, DocIndexer indexer, FeatureSwitches features, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), request.ProjectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (!await features.IsEnabledAsync(Feature.Boards, ct))
        {
            return FeatureSwitchExtensions.TurnedOff(Feature.Boards);
        }

        if (await GrafanaSourceAsync(db, orgId, request.ProjectId, id, ct) is not { } source)
        {
            return TypedResults.NotFound();
        }

        var folder = DocPaths.NormalizeFolder(request.Folder, out var folderError);
        if (folder is null)
        {
            return DataSourceEndpoints.Invalid("folder", folderError!);
        }

        var context = queries.Context(source);
        ImportedDashboard imported;
        List<GrafanaDataSource> grafanaSources;
        string? pageUrl;
        try
        {
            using var timeout = Within(ct);
            grafanaSources = await GrafanaAdapter.DataSourcesAsync(context, timeout.Token);
            using var json = await GrafanaAdapter.DashboardAsync(context, uid, timeout.Token);
            if (!json.RootElement.TryGetProperty("dashboard", out var dashboard) || dashboard.ValueKind != JsonValueKind.Object)
            {
                return DataSourceEndpoints.SourceFailed(new DataSourceException("Grafana didn't send that dashboard."));
            }

            if (!dashboard.TryGetProperty("panels", out _) && (dashboard.TryGetProperty("elements", out _) || dashboard.TryGetProperty("layout", out _)))
            {
                return DataSourceEndpoints.SourceFailed(new DataSourceException(
                    "This dashboard uses Grafana's new dashboard layout, which Pinmeld can't import yet. Save it in the classic layout to import it."));
            }

            imported = GrafanaImport.Convert(dashboard, grafanaSources);
            pageUrl = json.RootElement.TryGetProperty("meta", out var meta) && meta.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String
                ? GrafanaAdapter.PageUrl(context, url.GetString())
                : null;
        }
        catch (DataSourceException ex)
        {
            return DataSourceEndpoints.SourceFailed(ex);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return DataSourceEndpoints.SourceFailed(new DataSourceException("Grafana took too long to answer."));
        }

        // Panels whose queries go to SQL (or another source that isn't read-only) need an organisation Admin, as their metrics would.
        var skipped = imported.Skipped.ToList();
        var isAdmin = (await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct)).IsAllowed;
        var panels = new List<ImportedPanel>();
        foreach (var panel in imported.Panels)
        {
            if (panel.Query is { } q && !isAdmin && GrafanaAdapter.NeedsAdmin(JsonSerializer.SerializeToElement(q), grafanaSources))
            {
                skipped.Add($"{panel.Title}: its data source takes queries only organisation Admins write (such as SQL)");
                continue;
            }

            panels.Add(panel);
        }

        var userId = currentUser.Id!.Value;
        var now = queries.Now;
        var title = await FreeTitleAsync(db, orgId, request.ProjectId, folder, imported.Title, ct);
        var taken = new HashSet<string>(
            await db.Metrics.Where(m => m.OrganizationId == orgId && m.ProjectId == request.ProjectId).Select(m => m.Name).ToListAsync(ct),
            StringComparer.OrdinalIgnoreCase);

        var cards = new List<NewBoardCard>();
        var metrics = new List<Metric>();
        foreach (var panel in panels)
        {
            if (panel.Query is not { } query)
            {
                cards.Add(new NewBoardCard("note", panel.X, panel.Y, panel.W, panel.H, new Dictionary<string, string> { ["color"] = NoteColor }, panel.Text));
                continue;
            }

            var metric = new Metric
            {
                OrganizationId = orgId,
                ProjectId = request.ProjectId,
                DataSourceId = source.Id,
                Name = FreeName(taken, $"{imported.Title}: {panel.Title}"),
                Description = panel.Description,
                QueryJson = query.ToJsonString(),
                ViewJson = JsonSerializer.Serialize(panel.Unit is null ? (object)new { chart = panel.Chart } : new { chart = panel.Chart, unit = panel.Unit }),
                DefaultRange = imported.Range,
                CreatedByUserId = userId,
                CreatedAt = now,
                UpdatedAt = now,
            };
            metrics.Add(metric);
            cards.Add(new NewBoardCard("chart", panel.X, panel.Y, panel.W, panel.H, new Dictionary<string, string> { ["metricId"] = metric.Id.ToString() }));
        }

        // Beside the panels: where it came from, what the variables were, and what was left out.
        var right = GrafanaImport.Left + (24 * GrafanaImport.ColumnWidth) + 20;
        var about = About(imported, skipped, now);
        var aboutHeight = Math.Clamp(90 + (about.Count(c => c == '\n') * 20), 120, 480);
        cards.Add(new NewBoardCard("note", right, GrafanaImport.Top, 300, aboutHeight, new Dictionary<string, string> { ["color"] = "#bfdbfe" }, about));
        if (pageUrl is not null)
        {
            cards.Add(new NewBoardCard("link", right, GrafanaImport.Top + aboutHeight + 20, 300, 100,
                new Dictionary<string, string> { ["url"] = pageUrl, ["title"] = $"{imported.Title} in Grafana" }));
        }

        var doc = new Doc
        {
            OrganizationId = orgId, ProjectId = request.ProjectId, Kind = DocKinds.Board, CreatedByUserId = userId, CreatedAt = now, UpdatedByUserId = userId, UpdatedAt = now,
            Icon = "layout-dashboard",
        };
        doc.Place(folder, title);
        doc.State = BoardState.Build(cards, imported.Range);
        doc.Content = string.Join("\n\n", cards.Where(c => c.Text is not null).Select(c => c.Text!.Trim())
            .Concat(pageUrl is null ? [] : [$"[{imported.Title} in Grafana]({pageUrl})"]));

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Metrics.AddRange(metrics);
        db.Docs.Add(doc);
        db.DocRevisions.Add(DocEndpoints.Revision(doc, DocActions.Created, userId, now));
        await db.SaveChangesAsync(ct);
        await indexer.IndexDocAsync(doc, ct);
        await indexer.RelinkAsync(orgId, [doc.PathKey, doc.TitleKey], ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/docs/{doc.Id}", new ImportGrafanaResponse(doc.Id, doc.Title, doc.Folder, metrics.Count, skipped));
    }

    private static string About(ImportedDashboard imported, List<string> skipped, DateTime now)
    {
        var lines = new List<string> { $"Imported from the Grafana dashboard \"{imported.Title}\" on {now:d MMM yyyy}. Each chart asks Grafana, as its panel did." };
        if (imported.Variables.Count > 0)
        {
            lines.Add("");
            lines.Add("Its variables were fixed at: " + string.Join("; ", imported.Variables) + ".");
        }

        if (skipped.Count > 0)
        {
            lines.Add("");
            lines.Add("Not imported:");
            lines.AddRange(skipped.Take(15).Select(s => "- " + s));
            if (skipped.Count > 15)
            {
                lines.Add($"- and {skipped.Count - 15} more");
            }
        }

        return string.Join('\n', lines);
    }

    /// <summary>The dashboard's title as a doc title (characters titles can't have taken out), numbered if a doc in the folder has it.</summary>
    internal static async Task<string> FreeTitleAsync(PinmeldDbContext db, Guid orgId, Guid? projectId, string folder, string wanted, CancellationToken ct)
    {
        var swapped = new string([.. wanted.Select(c => c is '/' or '\\' ? '-' : c).Where(c => c is not ('[' or ']' or '|' or '#' or '^') && !char.IsControl(c))]);
        var clean = string.Join(' ', swapped.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        clean = clean.Length == 0 ? "Grafana dashboard" : clean[..Math.Min(clean.Length, Doc.MaxTitleLength - 6)].Trim();
        var title = clean;
        for (var n = 2; await DocEndpoints.PathTakenAsync(db, orgId, projectId, DocPaths.Key(folder, title), null, ct); n++)
        {
            title = $"{clean} ({n})";
        }

        return title;
    }

    /// <summary>A metric name (characters names can't have taken out) that the space doesn't have yet, numbered if needed. Adds it to <paramref name="taken"/>.</summary>
    private static string FreeName(HashSet<string> taken, string wanted)
    {
        var clean = new string([.. wanted.Where(c => c is not ('[' or ']' or '|' or '@') && !char.IsControl(c))]).Trim();
        clean = clean[..Math.Min(clean.Length, Metric.MaxNameLength - 5)].Trim();
        var name = clean;
        for (var n = 2; taken.Contains(name); n++)
        {
            name = $"{clean} ({n})";
        }

        taken.Add(name);
        return name;
    }

    private static async Task<DataSource?> GrafanaSourceAsync(PinmeldDbContext db, Guid orgId, Guid? projectId, Guid id, CancellationToken ct) =>
        await DataSourceEndpoints.UsableSourceAsync(db, orgId, projectId, id, ct) is { Kind: DataSourceKinds.Grafana } source ? source : null;

    private static CancellationTokenSource Within(CancellationToken ct)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        return timeout;
    }
}
