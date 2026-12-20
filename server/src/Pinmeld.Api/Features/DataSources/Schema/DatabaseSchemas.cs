using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Features.DataSources.Adapters.Sql;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.DataSources;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.DataSources.Schema;

/// <summary>
/// The tables of a connected database, with what people decided and noted about them.
/// </summary>
internal static class DatabaseSchemas
{
    public const int MaxNoteLength = 2000;

    internal static async Task<IResult> GetAsync(
        Guid orgId, Guid id, Guid? projectId, AccessService access, PinmeldDbContext db, SchemaMaps maps, CancellationToken ct)
    {
        var (source, manage, denied) = await SourceAsync(orgId, id, projectId, Permission.View, access, db, ct);
        if (source is null || !maps.HasMap(source.Kind))
        {
            return denied ?? TypedResults.NotFound();
        }

        var row = await maps.RowAsync(id, ct);
        if (row.ReadAt is null && row.LastErrorAt is null)
        {
            await maps.RefreshAsync(source, ct);
        }

        return TypedResults.Ok(Response(source, row, manage));
    }

    internal static async Task<IResult> RefreshAsync(Guid orgId, Guid id, AccessService access, PinmeldDbContext db, SchemaMaps maps, CancellationToken ct)
    {
        var (source, denied) = await AdminSourceAsync(orgId, id, access, db, maps, ct);
        if (source is null)
        {
            return denied!;
        }

        await maps.RefreshAsync(source, ct);
        return TypedResults.Ok(Response(source, await maps.RowAsync(id, ct), true));
    }

    internal static async Task<IResult> DecideAsync(
        Guid orgId, Guid id, SchemaRelationDecisionRequest request, AccessService access, PinmeldDbContext db, SchemaMaps maps, MetricQueryService queries, CancellationToken ct)
    {
        var (source, denied) = await AdminSourceAsync(orgId, id, access, db, maps, ct);
        if (source is null)
        {
            return denied!;
        }

        var row = await maps.RowAsync(id, ct);
        if (SchemaMaps.Model(row) is not { } model || !model.Relations.Any(r => r.Id == request.Id && r.Kind == SchemaRelation.Inferred))
        {
            return DataSourceEndpoints.Invalid("id", "That isn't a relation Pinmeld suggested.");
        }

        if (request.Decision is not ("confirm" or "dismiss" or "clear"))
        {
            return DataSourceEndpoints.Invalid("decision", "Write confirm, dismiss or clear.");
        }

        var decisions = SchemaMaps.Decisions(row);
        decisions.Confirmed.Remove(request.Id);
        decisions.Dismissed.Remove(request.Id);
        if (request.Decision != "clear")
        {
            (request.Decision == "confirm" ? decisions.Confirmed : decisions.Dismissed).Add(request.Id);
        }

        row.DecisionsJson = SchemaMaps.Write(decisions);
        await db.SaveChangesAsync(ct);
        queries.ForgetSchema(id);
        return TypedResults.Ok(Response(source, row, true));
    }

    internal static async Task<IResult> HideAsync(
        Guid orgId, Guid id, SchemaHiddenRequest request, AccessService access, PinmeldDbContext db, SchemaMaps maps, MetricQueryService queries, CancellationToken ct)
    {
        var (source, denied) = await AdminSourceAsync(orgId, id, access, db, maps, ct);
        if (source is null)
        {
            return denied!;
        }

        var row = await maps.RowAsync(id, ct);
        var decisions = SchemaMaps.Decisions(row);
        var known = SchemaMaps.Model(row)?.Tables.Select(t => t.Key).ToHashSet(StringComparer.Ordinal) ?? [];
        foreach (var table in request.Tables.Where(known.Contains))
        {
            decisions.Hidden.Remove(table);
            if (request.Hidden)
            {
                decisions.Hidden.Add(table);
            }
        }

        row.DecisionsJson = SchemaMaps.Write(decisions);
        await db.SaveChangesAsync(ct);
        queries.ForgetSchema(id);
        return TypedResults.Ok(Response(source, row, true));
    }

    internal static async Task<IResult> NoteAsync(
        Guid orgId, Guid id, SchemaNoteRequest request, AccessService access, PinmeldDbContext db, SchemaMaps maps, CancellationToken ct)
    {
        var (source, manage, denied) = await SourceAsync(orgId, id, request.ProjectId, Permission.Comment, access, db, ct);
        if (source is null || !maps.HasMap(source.Kind))
        {
            return denied ?? TypedResults.NotFound();
        }

        var row = await maps.RowAsync(id, ct);
        var decisions = SchemaMaps.Decisions(row);
        var table = SchemaMaps.Model(row)?.Tables.FirstOrDefault(t => t.Key == request.Table);
        if (table is null || (!manage && decisions.Hidden.Contains(table.Key)))
        {
            return DataSourceEndpoints.Invalid("table", "The schema has no such table.");
        }

        if (request.Column is { } column && !table.Columns.Any(c => c.Name == column))
        {
            return DataSourceEndpoints.Invalid("column", "The table has no such column.");
        }

        var text = request.Text.Trim();
        if (text.Length > MaxNoteLength)
        {
            return DataSourceEndpoints.Invalid("text", $"A note can be up to {MaxNoteLength} characters.");
        }

        var notes = SchemaMaps.Notes(row);
        var note = notes.GetValueOrDefault(table.Key) ?? new SchemaNote(null, []);
        if (request.Column is { } name)
        {
            if (text.Length == 0)
            {
                note.Columns.Remove(name);
            }
            else
            {
                note.Columns[name] = text;
            }
        }
        else
        {
            note = note with { Text = text.Length == 0 ? null : text };
        }

        if (note.Text is null && note.Columns.Count == 0)
        {
            notes.Remove(table.Key);
        }
        else
        {
            notes[table.Key] = note;
        }

        row.NotesJson = SchemaMaps.Write(notes);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(Response(source, row, manage));
    }

    internal static async Task<IResult> BoardAsync(
        Guid orgId, Guid id, SchemaBoardRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, SchemaMaps maps,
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

        if (await UsableDataSources.FindAsync(db, orgId, request.ProjectId, id, ct) is not { } source || !maps.HasMap(source.Kind))
        {
            return TypedResults.NotFound();
        }

        var folder = DocPaths.NormalizeFolder(request.Folder, out var folderError);
        if (folder is null)
        {
            return DataSourceEndpoints.Invalid("folder", folderError!);
        }

        var row = await maps.RowAsync(id, ct);
        if (row.ReadAt is null)
        {
            await maps.RefreshAsync(source, ct);
        }

        if (SchemaMaps.Model(row) is not { } stored)
        {
            return UsableDataSources.SourceFailed(new DataSourceException(row.LastError ?? "The schema hasn't been read yet."));
        }

        var model = SchemaMaps.Applied(stored, SchemaMaps.Decisions(row), withHidden: false);
        if (request.Table is { } focus && !model.Tables.Any(t => t.Key == focus))
        {
            return DataSourceEndpoints.Invalid("table", "The schema has no such table.");
        }

        var tables = SchemaBoard.Pick(model, request.Table, Math.Clamp(request.Hops ?? 1, 1, 3));
        if (tables.Count > SchemaBoard.MostTables)
        {
            return DataSourceEndpoints.Invalid("table",
                $"The schema has {tables.Count} tables, more than a board shows ({SchemaBoard.MostTables}): choose a table to start from.");
        }

        if (tables.Count == 0)
        {
            return DataSourceEndpoints.Invalid("table", "The schema has no tables to show.");
        }

        var (cards, arrows) = SchemaBoard.Build(model, tables, source.Id);
        var userId = currentUser.Id!.Value;
        var now = queries.Now;
        var title = await GrafanaEndpoints.FreeTitleAsync(db, orgId, request.ProjectId, folder,
            request.Table is { } t ? $"{source.Name} {t}" : $"{source.Name} schema", ct);
        var doc = new Doc
        {
            OrganizationId = orgId, ProjectId = request.ProjectId, Kind = DocKinds.Board, CreatedByUserId = userId, CreatedAt = now, UpdatedByUserId = userId, UpdatedAt = now,
            Icon = "database",
        };
        doc.Place(folder, title);
        doc.State = BoardState.Build(cards, null, arrows);
        doc.Content = string.Join("\n", tables.Select(t => t.Key));

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Docs.Add(doc);
        db.DocRevisions.Add(DocRevision.Of(doc, DocActions.Created, userId, now));
        await db.SaveChangesAsync(ct);
        await indexer.IndexDocAsync(doc, ct);
        await indexer.RelinkAsync(orgId, [doc.PathKey, doc.TitleKey], ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/docs/{doc.Id}", new SchemaBoardResponse(doc.Id, doc.Title, doc.Folder, tables.Count));
    }

    /* ------------------------------------------------------------------ shared */

    /// <summary>
    /// The source, for an organisation Admin (any of the organisation's, <c>Manage</c> true) or for someone with
    /// <paramref name="permission"/> in a space it's shared with.
    /// </summary>
    private static async Task<(DataSource? Source, bool Manage, IResult? Denied)> SourceAsync(
        Guid orgId, Guid id, Guid? projectId, Permission permission, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        if ((await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct)).IsAllowed)
        {
            return (await db.DataSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id && s.OrganizationId == orgId, ct), true, null);
        }

        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), projectId.AsProduct(), permission, ct);
        return !check.IsAllowed ? (null, false, check.Denied) : (await UsableDataSources.FindAsync(db, orgId, projectId, id, ct), false, null);
    }

    private static async Task<(DataSource? Source, IResult? Denied)> AdminSourceAsync(
        Guid orgId, Guid id, AccessService access, PinmeldDbContext db, SchemaMaps maps, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        if (!check.IsAllowed)
        {
            return (null, check.Denied);
        }

        var source = await db.DataSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id && s.OrganizationId == orgId, ct);
        return source is not null && maps.HasMap(source.Kind) ? (source, null) : (null, TypedResults.NotFound());
    }

    private static SchemaMapResponse Response(DataSource source, DataSourceSchema row, bool manage)
    {
        var stored = SchemaMaps.Model(row) ?? new SchemaModel([], []);
        var decisions = SchemaMaps.Decisions(row);
        var model = SchemaMaps.Applied(stored, decisions, withHidden: manage);
        var hidden = decisions.Hidden.ToHashSet(StringComparer.Ordinal);
        var notes = SchemaMaps.Notes(row);
        var error = row.LastErrorAt is { } failed && (row.ReadAt is null || failed > row.ReadAt) ? row.LastError : null;
        return new SchemaMapResponse(source.Id, source.Name, source.Kind, row.ReadAt, error, stored.Truncated,
            [.. model.Tables.Select(t =>
            {
                var note = notes.GetValueOrDefault(t.Key);
                return new SchemaTableResponse(t.Key, t.Schema, t.Name, t.Kind, t.Comment, t.Rows,
                    [.. t.Columns.Select(c => new SchemaColumnResponse(c.Name, c.Type, SqlAdapter.TypeClass(c.Type), c.Nullable, c.PrimaryKey, c.Default, c.Comment,
                        note?.Columns.GetValueOrDefault(c.Name)))],
                    t.Indexes, t.Measures, note?.Text, hidden.Contains(t.Key));
            })],
            [.. model.Relations.Select(r => new SchemaRelationResponse(r.Id, r.FromKey, r.FromColumns, r.ToKey, r.ToColumns, r.Kind, r.Note))],
            [.. SchemaMaps.Changes(row).Take(50)], manage);
    }
}
