using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.SiteMaps;

/// <param name="By">Who ticked it.</param>
public sealed record SiteMapCheckDone(DocActor By, DateTime At);

/// <summary>One item of an element's checklist.</summary>
/// <param name="Route">The route of the page the element is on.</param>
/// <param name="Selector">The element's CSS selector; <c>body</c> for the page as a whole.</param>
/// <param name="Kind">What the element was when its checklist was started: field, button, heading… or page.</param>
/// <param name="Label">The element's short label then.</param>
/// <param name="Done">The tick, for the run asked about (or for good, when ticks don't reset); null when it isn't ticked.</param>
public sealed record SiteMapCheckResponse(
    Guid Id, string Route, string Selector, string Kind, string? Label, string Text, int Position, DocActor CreatedBy, DateTime CreatedAt,
    SiteMapCheckDone? Done);

/// <param name="StartUrl">Where the map's latest run started: the extension shows checklists only on that site.</param>
/// <param name="ResetEachRun">Ticks are kept per run, so each run starts with nothing ticked; otherwise they're kept until unticked.</param>
/// <param name="CanEdit">Whether the caller can add, change and tick checks (Commenter and above).</param>
/// <param name="RunId">The run the ticks are for, when they reset each run: the one asked for, or the latest.</param>
public sealed record SiteMapChecksResponse(
    string StartUrl, bool ResetEachRun, bool CanEdit, Guid? RunId, IReadOnlyList<SiteMapCheckResponse> Checks);

/// <param name="Route">The route of the page the element is on, as the map shows it.</param>
/// <param name="Selector">The element's CSS selector, from the page's skeleton; <c>body</c> for the page as a whole.</param>
/// <param name="Kind">What the element is: a skeleton box's kind, or page.</param>
/// <param name="Label">Its short label, to show if the element is gone from later runs.</param>
/// <param name="Texts">The items to add, in order (at most 40).</param>
public sealed record AddSiteMapChecksRequest(string Route, string Selector, string? Kind, string? Label, IReadOnlyList<string> Texts);

public sealed record UpdateSiteMapCheckRequest(string Text);

/// <param name="RunId">The run it's ticked on, when ticks reset each run; the latest when left out.</param>
public sealed record SetSiteMapCheckDoneRequest(bool Done, Guid? RunId = null);

public sealed record SetSiteMapCheckSettingsRequest(bool ResetEachRun);

/// <summary>
/// Checklists on a site map's elements: things a crawl can't check (that a field's error is read out, that a menu opens
/// with the keyboard), kept on an element by its page's route and selector and ticked by hand, per run or for good.
/// </summary>
internal static class SiteMapChecks
{
    /// <summary>The selector of a page's own checklist, not an element's.</summary>
    public const string PageSelector = "body";

    private static readonly HashSet<string> Kinds =
        ["page", "landmark", "heading", "text", "image", "media", "button", "link", "form", "field", "clickable"];

    public static RouteGroupBuilder MapSiteMapCheckEndpoints(this RouteGroupBuilder maps)
    {
        maps.MapGet("/checks", ListAsync).Produces<SiteMapChecksResponse>()
            .WithSummary("The map's checklists, with the ticks for a run (the latest when left out)");
        maps.MapPost("/checks", AddAsync).Produces<List<SiteMapCheckResponse>>(StatusCodes.Status201Created)
            .WithSummary("Add items to an element's checklist (Commenter and above)");
        maps.MapPatch("/checks/{checkId:guid}", UpdateAsync).Produces<SiteMapCheckResponse>()
            .WithSummary("Change an item's text (Commenter and above)");
        maps.MapDelete("/checks/{checkId:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Remove an item from its checklist (Commenter and above)");
        maps.MapPut("/checks/{checkId:guid}/done", SetDoneAsync).Produces<SiteMapCheckResponse>()
            .WithSummary("Tick or untick an item, on a run or for good, as the map keeps ticks (Commenter and above)");
        maps.MapPut("/check-settings", SetSettingsAsync).Produces<SiteMapChecksResponse>()
            .WithSummary("Whether ticks reset with each run (Commenter and above)");
        return maps;
    }

    internal static async Task<IResult> ListAsync(
        Guid docId, Guid? runId, AccessService access, PinmeldDbContext db, Demo.DemoPolicy demo, HttpContext http, CancellationToken ct)
    {
        var (map, denied) = await SiteMapEndpoints.MapAsync(docId, Permission.View, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var (run, missing) = await RunAsync(map!, runId, db, ct);
        if (missing is not null)
        {
            return missing;
        }

        var checks = await db.SiteMapChecks.AsNoTracking().Where(c => c.DocId == docId)
            .OrderBy(c => c.Route).ThenBy(c => c.Selector).ThenBy(c => c.Position).ThenBy(c => c.CreatedAt).ToListAsync(ct);
        return TypedResults.Ok(new SiteMapChecksResponse(map!.StartUrl, map.ChecksResetEachRun, await CanEditAsync(docId, access, db, demo, http, ct),
            map.ChecksResetEachRun ? run : null, await ResponsesAsync(checks, run, db, ct)));
    }

    internal static async Task<IResult> AddAsync(
        Guid docId, AddSiteMapChecksRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, Demo.DemoPolicy demo,
        HttpContext http, TimeProvider clock, CancellationToken ct)
    {
        if (await EditableAsync(docId, access, db, demo, http, ct) is { } denied)
        {
            return denied;
        }

        var errors = new Dictionary<string, string[]>();
        var route = request.Route?.Trim() ?? "";
        if (route.Length is 0 or > SiteMap.MaxUrlLength)
        {
            errors["route"] = ["Give the route of the page the element is on."];
        }

        var selector = request.Selector?.Trim() ?? "";
        if (selector.Length is 0 or > SiteMapCheck.MaxSelectorLength)
        {
            errors["selector"] = [$"Give the element's CSS selector, at most {SiteMapCheck.MaxSelectorLength} characters."];
        }

        var kind = string.IsNullOrWhiteSpace(request.Kind) ? (selector == PageSelector ? "page" : "") : SiteMapDetails.CheckKind(request.Kind.Trim());
        if (kind.Length > 0 && !Kinds.Contains(kind))
        {
            errors["kind"] = ["The kind is one of the skeleton's: field, button, link, heading… or page."];
        }

        var texts = (request.Texts ?? []).Select(t => t?.Trim() ?? "").ToList();
        if (texts.Count == 0 || texts.Any(t => t.Length is 0 or > SiteMapCheck.MaxTextLength))
        {
            errors["texts"] = [$"Give at least one item, each at most {SiteMapCheck.MaxTextLength} characters."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var onElement = await db.SiteMapChecks.Where(c => c.DocId == docId && c.Route == route && c.Selector == selector)
            .Select(c => (int?)c.Position).ToListAsync(ct);
        if (onElement.Count + texts.Count > SiteMapCheck.MaxPerElement)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["texts"] = [$"An element's checklist has at most {SiteMapCheck.MaxPerElement} items."] });
        }

        if (await db.SiteMapChecks.CountAsync(c => c.DocId == docId, ct) + texts.Count > SiteMapCheck.MaxPerMap)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["texts"] = [$"A map keeps at most {SiteMapCheck.MaxPerMap} checklist items."] });
        }

        var label = string.IsNullOrWhiteSpace(request.Label) ? null : Truncate(request.Label.Trim(), SiteMapCheck.MaxLabelLength);
        var next = (onElement.Max() ?? -1) + 1;
        var now = clock.GetUtcNow().UtcDateTime;
        var added = texts.Select((text, i) => new SiteMapCheck
        {
            DocId = docId, Route = route, Selector = selector, Kind = kind, Label = label, Text = text, Position = next + i,
            CreatedByUserId = currentUser.Id!.Value, CreatedAt = now,
        }).ToList();
        db.SiteMapChecks.AddRange(added);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/docs/{docId}/sitemap/checks", await ResponsesAsync(added, null, db, ct));
    }

    internal static async Task<IResult> UpdateAsync(
        Guid docId, Guid checkId, UpdateSiteMapCheckRequest request, AccessService access, PinmeldDbContext db, Demo.DemoPolicy demo, HttpContext http,
        CancellationToken ct)
    {
        if (await EditableAsync(docId, access, db, demo, http, ct) is { } denied)
        {
            return denied;
        }

        var text = request.Text?.Trim() ?? "";
        if (text.Length is 0 or > SiteMapCheck.MaxTextLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["text"] = [$"An item is 1 to {SiteMapCheck.MaxTextLength} characters."] });
        }

        var check = await db.SiteMapChecks.SingleOrDefaultAsync(c => c.Id == checkId && c.DocId == docId, ct);
        if (check is null)
        {
            return TypedResults.NotFound();
        }

        check.Text = text;
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok((await ResponsesAsync([check], null, db, ct))[0]);
    }

    internal static async Task<IResult> DeleteAsync(
        Guid docId, Guid checkId, AccessService access, PinmeldDbContext db, Demo.DemoPolicy demo, HttpContext http, CancellationToken ct)
    {
        if (await EditableAsync(docId, access, db, demo, http, ct) is { } denied)
        {
            return denied;
        }

        await db.SiteMapCheckMarks.Where(m => m.CheckId == checkId && m.DocId == docId).ExecuteDeleteAsync(ct);
        return await db.SiteMapChecks.Where(c => c.Id == checkId && c.DocId == docId).ExecuteDeleteAsync(ct) == 0
            ? TypedResults.NotFound()
            : TypedResults.NoContent();
    }

    internal static async Task<IResult> SetDoneAsync(
        Guid docId, Guid checkId, SetSiteMapCheckDoneRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db,
        Demo.DemoPolicy demo, HttpContext http, TimeProvider clock, CancellationToken ct)
    {
        if (await EditableAsync(docId, access, db, demo, http, ct) is { } denied)
        {
            return denied;
        }

        var check = await db.SiteMapChecks.AsNoTracking().SingleOrDefaultAsync(c => c.Id == checkId && c.DocId == docId, ct);
        if (check is null)
        {
            return TypedResults.NotFound();
        }

        var map = await db.SiteMaps.AsNoTracking().SingleAsync(m => m.DocId == docId, ct);
        var (run, missing) = await RunAsync(map, request.RunId, db, ct);
        if (missing is not null)
        {
            return missing;
        }

        if (map.ChecksResetEachRun && run is null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Map the site first: ticks are kept per run.");
        }

        var key = map.ChecksResetEachRun ? run!.Value : SiteMapCheckMark.Lasting;
        var mark = await db.SiteMapCheckMarks.SingleOrDefaultAsync(m => m.CheckId == checkId && m.RunId == key, ct);
        if (request.Done && mark is null)
        {
            db.SiteMapCheckMarks.Add(new SiteMapCheckMark
            {
                CheckId = checkId, DocId = docId, RunId = key, ByUserId = currentUser.Id!.Value, At = clock.GetUtcNow().UtcDateTime,
            });
        }
        else if (!request.Done && mark is not null)
        {
            db.SiteMapCheckMarks.Remove(mark);
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok((await ResponsesAsync([check], run, db, ct))[0]);
    }

    internal static async Task<IResult> SetSettingsAsync(
        Guid docId, SetSiteMapCheckSettingsRequest request, AccessService access, PinmeldDbContext db, Demo.DemoPolicy demo, HttpContext http,
        CancellationToken ct)
    {
        if (await EditableAsync(docId, access, db, demo, http, ct) is { } denied)
        {
            return denied;
        }

        var map = await db.SiteMaps.SingleAsync(m => m.DocId == docId, ct);
        map.ChecksResetEachRun = request.ResetEachRun;
        await db.SaveChangesAsync(ct);
        return await ListAsync(docId, null, access, db, demo, http, ct);
    }

    /* ------------------------------------------------------------------ helpers */

    /// <summary>
    /// The run ticks are for: the one asked for (which must be the map's), or the latest. Ticks kept for good ignore it,
    /// so it's null then.
    /// </summary>
    private static async Task<(Guid? Run, IResult? Missing)> RunAsync(SiteMap map, Guid? runId, PinmeldDbContext db, CancellationToken ct)
    {
        if (!map.ChecksResetEachRun)
        {
            return (null, null);
        }

        if (runId is { } id)
        {
            return await db.SiteMapRuns.AnyAsync(r => r.Id == id && r.DocId == map.DocId, ct) ? (id, null) : (null, TypedResults.NotFound());
        }

        var latest = await db.SiteMapRuns.AsNoTracking().Where(r => r.DocId == map.DocId).OrderByDescending(r => r.StartedAt)
            .Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
        return (latest, null);
    }

    /// <summary>Commenters and above change checklists, except the demo's visitors, who only look round its sample map.</summary>
    private static async Task<bool> CanEditAsync(
        Guid docId, AccessService access, PinmeldDbContext db, Demo.DemoPolicy demo, HttpContext http, CancellationToken ct) =>
        (await access.CheckDocAsync(docId.AsDoc(), Permission.Comment, ct)).IsAllowed
        && !(demo.Enabled && await Demo.DemoCaller.LimitedUserAsync(http, db, ct) is not null);

    private static async Task<IResult?> EditableAsync(
        Guid docId, AccessService access, PinmeldDbContext db, Demo.DemoPolicy demo, HttpContext http, CancellationToken ct)
    {
        var (_, denied) = await SiteMapEndpoints.MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        return demo.Enabled && await Demo.DemoCaller.LimitedUserAsync(http, db, ct) is not null
            ? TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Checklists can't be changed in the demo.")
            : null;
    }

    private static async Task<List<SiteMapCheckResponse>> ResponsesAsync(
        IReadOnlyList<SiteMapCheck> checks, Guid? run, PinmeldDbContext db, CancellationToken ct)
    {
        if (checks.Count == 0)
        {
            return [];
        }

        var docId = checks[0].DocId;
        var lasting = run is null;
        var key = run ?? SiteMapCheckMark.Lasting;
        if (lasting)
        {
            // Ticks kept for good only count when the map keeps them that way; a map that resets ticks has none without a run.
            var resets = await db.SiteMaps.AsNoTracking().Where(m => m.DocId == docId).Select(m => m.ChecksResetEachRun).SingleAsync(ct);
            if (resets)
            {
                key = await db.SiteMapRuns.AsNoTracking().Where(r => r.DocId == docId).OrderByDescending(r => r.StartedAt)
                    .Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct) ?? Guid.NewGuid();
            }
        }

        var ids = checks.Select(c => c.Id).ToList();
        var marks = await db.SiteMapCheckMarks.AsNoTracking().Where(m => m.DocId == docId && m.RunId == key && ids.Contains(m.CheckId))
            .ToDictionaryAsync(m => m.CheckId, ct);
        var userIds = checks.Select(c => c.CreatedByUserId).Concat(marks.Values.Select(m => m.ByUserId)).Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new DocActor(u.Id, u.PreferredName ?? u.DisplayName, u.DisplayName), ct);
        DocActor Person(Guid id) => people.GetValueOrDefault(id) ?? new DocActor(id, "Someone");
        return [.. checks.Select(c => new SiteMapCheckResponse(c.Id, c.Route, c.Selector, c.Kind, c.Label, c.Text, c.Position, Person(c.CreatedByUserId), c.CreatedAt,
            marks.TryGetValue(c.Id, out var m) ? new SiteMapCheckDone(Person(m.ByUserId), m.At) : null))];
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
