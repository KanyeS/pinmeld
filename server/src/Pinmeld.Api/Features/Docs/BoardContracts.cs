using System.ComponentModel;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using YDotNet.Document.Cells;

namespace Pinmeld.Api.Features.Docs;

/// <summary>A card on a board, as the AI tools see it. Positions are on the board (or inside the column, when it's in one).</summary>
public sealed record BoardCardInfo(
    string Id, string Type, double X, double Y, double W, double H, string? Column = null, string? Color = null,
    Guid? DocId = null, string? DocTitle = null, string? DocFolder = null, string? Text = null, string? Url = null, string? Title = null,
    string? Description = null);

/// <summary>An arrow someone drew between two cards.</summary>
/// <param name="Animation">"fast" or "slow" when its dashes move along it (as in a doc's diagrams), else null.</param>
public sealed record BoardArrowInfo(string Id, string From, string To, string? Label = null, string? Animation = null);

/// <summary>An arrow the board draws by itself, because one doc on it links another with [[...]].</summary>
public sealed record BoardLinkInfo(string From, string To);

public sealed record BoardInfo(
    Guid Id, Guid OrganizationId, string Folder, string Title, bool CanEdit, IReadOnlyList<BoardCardInfo> Cards, IReadOnlyList<BoardArrowInfo> Arrows,
    IReadOnlyList<BoardLinkInfo> DocLinks);

/// <summary>One change to a board, for the edit_board tool.</summary>
public sealed record BoardOperation(
    [property: Description("add_doc, add_note, add_link, add_column, move, update, remove or connect")] string Op,
    [property: Description("For add_*: a name of your choosing for the new card, so later operations in this call can use it as an id")] string? Ref = null,
    [property: Description("move, update, remove: the card's (or, for update and remove, an arrow's) id or ref")] string? Id = null,
    [property: Description("add_doc: the doc's id, title, or Folder/Title")] string? Doc = null,
    [property: Description("add_note, update: the note's text (plain text; [[Doc title]] links a doc)")] string? Text = null,
    [property: Description("add_link: the web address")] string? Url = null,
    [property: Description("add_column, add_link, update: the column's or link's title")] string? Title = null,
    [property: Description("add_link: a description to show (read from the page if left out)")] string? Description = null,
    [property: Description("add_*, update: a note's colour, #rrggbb (notes default to pale yellow)")] string? Color = null,
    [property: Description("add_*, move, connect: the column's id or ref to put the card in; move with \"\" takes it out")] string? Column = null,
    [property: Description("add_*, move: left edge on the board. Leave x and y out to have cards laid out tidily")] double? X = null,
    [property: Description("add_*, move: top edge on the board")] double? Y = null,
    [property: Description("add_*, move: width")] double? W = null,
    [property: Description("add_*, move: height (notes, docs and links grow with their content)")] double? H = null,
    [property: Description("connect: the card the arrow starts at (id or ref)")] string? From = null,
    [property: Description("connect: the card the arrow points to (id or ref)")] string? To = null,
    [property: Description("connect, update: the arrow's label; update with \"\" clears it")] string? Label = null,
    [property: Description("connect, update: animate the arrow (its dashes move along it): \"fast\" or \"slow\"; update with \"none\" stops it")] string? Animation = null);

/// <summary>What edit_board did: the new cards' ids by the refs given, and the board afterwards.</summary>
public sealed record BoardEditResult(IReadOnlyDictionary<string, string> Created, IReadOnlyList<string> Notes, BoardInfo Board);
