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

/// <summary>Boards, for an assistant: making one, reading it, and changing its cards and arrows.</summary>
[McpServerToolType]
internal static class BoardTools
{
    [McpServerTool(Name = "create_board", OpenWorld = false), Description(
        "Create an empty board in an organisation: a canvas of cards (docs, notes, links, columns) with arrows between them. " +
        "Then add to it with edit_board. Titles are unique per folder, like docs'.")]
    public static async Task<string> CreateBoard(
        [Description("Organisation id")] Guid orgId, [Description("Title")] string title,
        DocCreator docs, CancellationToken ct, [Description("Folder path, e.g. Research/Interviews; empty for the top level")] string? folder = null,
        [Description("Product id (from list_projects) whose space it goes in, so only people with access to that product see it; omit for the organisation's General space")] Guid? productId = null)
    {
        var created = ToolResults.Value<DocSummaryResponse>(
            await docs.CreateAsync(orgId, new CreateDocRequest(folder, title, DocKinds.Board, ProjectId: productId), ct));
        return ToolResults.ToJson(new { created.Id, created.Folder, created.Title, created.Kind });
    }

    [McpServerTool(Name = "read_board", ReadOnly = true), Description(
        "A board's cards and arrows as they are now (including changes people are making right now). Cards have an id, a type " +
        "(doc, note, link, column, image, task), a position and size, and the column they're in (positions inside a column are relative " +
        "to it). Doc cards name their doc; notes have their text. docLinks are arrows the board draws because one doc links another.")]
    public static async Task<string> ReadBoard([Description("Board id")] Guid boardId, AccessService access, BoardEditor boards, CancellationToken ct)
    {
        var check = await access.CheckDocAsync(boardId.AsDoc(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            ToolResults.Ok(check.Denied!);
        }

        var board = await boards.ReadAsync(boardId, check.Access!.Role.Grants(Permission.Comment), ct)
            ?? throw new McpException("That isn't a board, or you don't have access to it. Docs are read with read_doc.");
        return ToolResults.ToJson(board);
    }

    [McpServerTool(Name = "edit_board", OpenWorld = false), Description(
        "Change a board with a list of operations, applied in order as one change (people with it open see it at once; one undo " +
        "reverts it). add_doc puts a doc on it (by id, title or Folder/Title); add_note adds a sticky note; add_link a web page; " +
        "add_column a column, and add_* with column puts the card into one (cards stack top to bottom in it). move, update and " +
        "remove change cards (or an arrow's label, or remove an arrow); connect draws an arrow from one card to another, with an " +
        "optional label. Give new cards a ref to use them in later operations of the same call. Leave out x and y and new cards " +
        "are laid out tidily beside what's there. Read the board first when changing what's on it.")]
    public static async Task<string> EditBoard(
        [Description("Board id")] Guid boardId, [Description("The changes, in order")] IReadOnlyList<BoardOperation> operations,
        AccessService access, PinmeldDbContext db, BoardEditor boards, CancellationToken ct)
    {
        await DocTools.RequireEditAsync(boardId, access, db, ct);
        try
        {
            var result = await boards.EditAsync(boardId, operations, ct) ?? throw new McpException("Not found, or you don't have access to it.");
            return ToolResults.ToJson(result);
        }
        catch (InvalidOperationException e)
        {
            throw new McpException(e.Message);
        }
    }

    /// <summary>Tools that work on boards: hidden and refused while boards (or docs) are turned off.</summary>
    public static readonly HashSet<string> Names = new(StringComparer.Ordinal) { "create_board", "read_board", "edit_board" };
}
