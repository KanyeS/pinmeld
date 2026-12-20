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

/// <param name="TypeClass">date, number, text or boolean: how the chart builder treats it.</param>
/// <param name="Note">What people wrote about it in Pinmeld.</param>
public sealed record SchemaColumnResponse(string Name, string Type, string TypeClass, bool Nullable, bool PrimaryKey, string? Default, string? Comment, string? Note);

/// <param name="Key">schema.table, or the table alone where there are no schemas.</param>
/// <param name="Hidden">An Admin hid it: only Admins see it, and the chart builder doesn't offer it.</param>
public sealed record SchemaTableResponse(
    string Key, string Schema, string Name, string Kind, string? Comment, long? Rows, IReadOnlyList<SchemaColumnResponse> Columns, IReadOnlyList<SchemaIndex> Indexes,
    IReadOnlyList<string> Measures, string? Note, bool Hidden);

/// <param name="Kind">declared, inferred (suggested by Pinmeld) or confirmed (a suggestion an Admin confirmed).</param>
public sealed record SchemaRelationResponse(string Id, string From, IReadOnlyList<string> FromColumns, string To, IReadOnlyList<string> ToColumns, string Kind, string? Note);

/// <param name="ReadAt">When the schema was last read; none before the first read.</param>
/// <param name="Error">Why the last read failed, if it did (the map is then the last good read).</param>
/// <param name="Truncated">The source has more tables than a map keeps.</param>
/// <param name="CanManage">An organisation Admin: can read it again, confirm relations and hide tables.</param>
public sealed record SchemaMapResponse(
    Guid SourceId, string SourceName, string Kind, DateTime? ReadAt, string? Error, bool Truncated, IReadOnlyList<SchemaTableResponse> Tables,
    IReadOnlyList<SchemaRelationResponse> Relations, IReadOnlyList<SchemaChange> Changes, bool CanManage);

/// <param name="Decision">confirm or dismiss a suggested relation; clear to undo either.</param>
public sealed record SchemaRelationDecisionRequest(string Id, string Decision);

public sealed record SchemaHiddenRequest(IReadOnlyList<string> Tables, bool Hidden);

/// <param name="Column">The column the note is on; none for the table.</param>
/// <param name="Text">The note; empty removes it.</param>
public sealed record SchemaNoteRequest(Guid? ProjectId, string Table, string? Column, string Text);

/// <param name="Table">Only this table and those near it; none for all of them.</param>
/// <param name="Hops">How many relations away from <paramref name="Table"/> to go (1 to 3).</param>
public sealed record SchemaBoardRequest(Guid? ProjectId, string? Folder, string? Table, int? Hops);

public sealed record SchemaBoardResponse(Guid BoardId, string Title, string Folder, int Tables);

/// <summary>
/// Schema maps of data sources that have them (databases, Power BI): their tables and how they relate, for the people of
/// the spaces a source is shared with. Structure only, never data. Admins read them again, confirm or dismiss the
/// relations Pinmeld suggests, and hide tables; anyone who can comment describes tables and columns.
/// </summary>
internal static class SchemaEndpoints
{
    public static IEndpointRouteBuilder MapSchemaEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/orgs/{orgId:guid}/data-sources/{id:guid}/schema").WithTags("Data sources").RequireAuthorization();
        group.MapGet("/", DatabaseSchemas.GetAsync).Produces<SchemaMapResponse>().WithSummary("A data source's schema map: its tables and relations: ?projectId=");
        group.MapPost("/refresh", DatabaseSchemas.RefreshAsync).Produces<SchemaMapResponse>().WithSummary("Read the schema again (organisation Admins)");
        group.MapPut("/relations", DatabaseSchemas.DecideAsync).Produces<SchemaMapResponse>().WithSummary("Confirm or dismiss a relation Pinmeld suggested (organisation Admins)");
        group.MapPut("/hidden", DatabaseSchemas.HideAsync).Produces<SchemaMapResponse>().WithSummary("Hide tables from the map and the chart builder, or show them again (organisation Admins)");
        group.MapPut("/notes", DatabaseSchemas.NoteAsync).Produces<SchemaMapResponse>().WithSummary("Describe a table or a column");
        group.MapPost("/board", DatabaseSchemas.BoardAsync).Produces<SchemaBoardResponse>(StatusCodes.Status201Created)
            .WithSummary("Make a board of the schema: a card per table, arrows for relations");
        return app;
    }
}
