using System.ComponentModel;
using System.Reflection;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.DataSources;
using Pinmeld.Api.Features.DataSources.Schema;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Infrastructure.Persistence;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Pinmeld.Api.Features.Mcp;

/// <summary>
/// What an assistant needs to write docs that use everything a doc can do: the syntax (<see cref="SyntaxUri"/>, also a
/// resource) and the names that charts and tables are embedded by, so it never has to guess them.
/// </summary>
[McpServerToolType]
internal static class DocWritingTools
{
    /// <summary>The syntax reference as a resource. Two parts after the scheme, so it's never a doc's address (those have three).</summary>
    public const string SyntaxUri = DocFiles.Scheme + "help/doc-syntax.md";

    public static readonly HashSet<string> Names = new(StringComparer.Ordinal) { "doc_syntax", "list_charts", "get_doc_video_upload_url" };

    /// <summary>Tables listed per data source, at most; search narrows them.</summary>
    private const int MaxTables = 100;

    private static readonly Lazy<string> Syntax = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Pinmeld.Api.Mcp.DocSyntax.md")
            ?? throw new InvalidOperationException("DocSyntax.md isn't embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    /// <summary>The doc syntax reference (Features/Mcp/DocSyntax.md).</summary>
    public static string SyntaxText => Syntax.Value;

    [McpServerTool(Name = "doc_syntax", ReadOnly = true), Description(
        "Everything a doc's Markdown can do, with examples: links, embeds (other docs, boards, live charts, database tables and " +
        "diagrams, Figma frames, RSS feeds, videos), callouts, task lists, maths, footnotes and logic. Read it before writing a doc that " +
        "uses more than plain Markdown. The same text is the resource " + SyntaxUri + ".")]
    public static string DocSyntax() => SyntaxText;

    [McpServerTool(Name = "get_doc_video_upload_url", OpenWorld = false), Description(
        "A one-off way to add a video file (a recording you made, or one of the person's) to a doc from the person's terminal, as " +
        "them: an address, a token (valid 15 minutes, for this doc only) and a curl command. This server can't read their files, so " +
        "run the command next to the video (change the file's name in it). Its answer has embed: put that text in the doc with " +
        "edit_doc, on a line of its own, and the video plays there; add |Title before the ]] to name it. WebM or MP4, at most 100 MB. " +
        "YouTube, Vimeo and other web videos need no upload: write ![[video:https://…]]. With the Pinmeld review plugin, its " +
        "add_video_to_doc does this in one step. Don't put the token in files or commits.")]
    public static async Task<string> GetDocVideoUploadUrl(
        [Description("Doc id")] Guid docId, IHttpContextAccessor http, AccessService access, CurrentUser currentUser, PinmeldDbContext db,
        DocVideoUploadTokens tokens, Demo.DemoPolicy demo, CancellationToken ct, [Description("The file's type: webm (the default) or mp4")] string format = "webm") =>
        ToolResults.ToJson(await DocVideoEndpoints.TicketAsync(
            docId, format.Trim().TrimStart('.').ToLowerInvariant(), http.HttpContext!.Request, access, currentUser, db, tokens, demo, ct));

    [McpServerTool(Name = "list_charts", ReadOnly = true), Description(
        "The charts saved in a doc space and the data sources shared with it (with their tables, for those with a schema map), " +
        "each with the exact text that embeds it in a doc of that space: ![[metric:Name]], ![[table:Source/schema.table]], " +
        "![[schema:Source]]. Charts and tables only show in docs of the space they're listed for.")]
    public static async Task<string> ListCharts(
        [Description("Organisation id")] Guid orgId, AccessService access, PinmeldDbContext db, MetricQueryService queries, SchemaMaps maps, CancellationToken ct,
        [Description("Product id (from list_projects) for that product's space; omit for the organisation's General space")] Guid? productId = null,
        [Description("Only tables whose name contains this")] string? search = null)
    {
        var metrics = ToolResults.Value<List<MetricResponse>>(await MetricEndpoints.ListAsync(orgId, productId, access, db, ct));
        var sources = ToolResults.Value<List<UsableDataSourceResponse>>(await DataSourceEndpoints.UsableAsync(orgId, productId, access, db, queries, ct));

        var sourceList = new List<object>();
        foreach (var source in sources)
        {
            if (!maps.HasMap(source.Kind))
            {
                sourceList.Add(new { source.Name, Kind = source.KindName });
                continue;
            }

            SchemaMapResponse map;
            try
            {
                map = ToolResults.Value<SchemaMapResponse>(await SchemaEndpoints.GetAsync(orgId, source.Id, productId, access, db, maps, ct));
            }
            catch (McpException e)
            {
                sourceList.Add(new { source.Name, Kind = source.KindName, SchemaError = e.Message });
                continue;
            }

            var tables = map.Tables
                .Where(t => !t.Hidden && (string.IsNullOrWhiteSpace(search) || t.Key.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)))
                .ToList();
            sourceList.Add(new
            {
                source.Name,
                Kind = source.KindName,
                Diagram = $"![[schema:{source.Name}]]",
                SchemaError = map.Error,
                Tables = tables.Take(MaxTables).Select(t => new { t.Key, t.Rows, t.Comment, Embed = $"![[table:{source.Name}/{t.Key}]]" }),
                MoreTables = tables.Count > MaxTables ? tables.Count - MaxTables : (int?)null,
            });
        }

        return ToolResults.ToJson(new
        {
            Charts = metrics.Select(m => new { m.Name, m.Description, DataSource = m.DataSourceName, m.DefaultRange, Embed = $"![[metric:{m.Name}]]" }),
            DataSources = sourceList,
            Note = metrics.Count == 0 && sources.Count == 0
                ? "Nothing to chart in this space yet: an organisation Admin connects data sources and shares them with spaces, and people save charts on them in the app."
                : "Add @7d (h, d or y) to a chart's embed for another time range. To chart something new, ask the person to save it as a chart in the app first.",
        });
    }
}
