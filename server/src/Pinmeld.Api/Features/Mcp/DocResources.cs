using System.Globalization;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Hosting;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Pinmeld.Api.Features.Mcp;

/// <summary>
/// Docs as MCP resources, so a client can offer them to attach the way it offers files (<c>@</c> in Claude Code):
/// <c>pinmeld://org/space/Folder/Title.md</c>, for each doc the person can see in each of their organisations.
/// </summary>
internal static class DocResources
{
    private const int PageSize = 500;
    private const string Markdown = "text/markdown";

    public static async ValueTask<ListResourcesResult> ListAsync(RequestContext<ListResourcesRequestParams> context, CancellationToken ct)
    {
        var services = context.Services!;
        if (!await services.GetRequiredService<FeatureSwitches>().IsEnabledAsync(Feature.Docs, ct))
        {
            return new() { Resources = [] };
        }

        var files = services.GetRequiredService<DocFiles>();
        var orgs = await files.OrganizationsAsync(ct);
        var orgSlugs = DocFiles.Slugs(orgs);
        var all = new List<Resource>();
        foreach (var (orgId, orgName) in orgs)
        {
            var docs = (await files.ListAsync(orgId, ct)).Where(d => DocFiles.Readable(d.Kind)).ToList();
            var spaces = DocFiles.SpaceSlugs(docs);
            all.AddRange(docs.Select(d => new Resource
            {
                Uri = DocFiles.ResourceUri(orgSlugs[orgId], d.ProjectId is { } p ? spaces[p] : "general", d),
                Name = d.Path,
                Title = d.Title,
                Description = $"{(d.Kind == Domain.Docs.DocKinds.Doc ? "Doc" : char.ToUpperInvariant(d.Kind[0]) + d.Kind[1..])} in {d.Space}" + (orgs.Count > 1 ? $", {orgName}" : ""),
                MimeType = Markdown,
            }));
        }

        // The syntax reference first, on the first page only.
        all.Insert(0, new Resource
        {
            Uri = DocWritingTools.SyntaxUri,
            Name = "doc-syntax.md",
            Title = "Pinmeld doc syntax",
            Description = "Everything a doc's Markdown can do: links, embeds (charts, tables, Figma frames, feeds), callouts, maths and logic",
            MimeType = Markdown,
        });
        var start = int.TryParse(context.Params?.Cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var from) ? Math.Clamp(from, 0, all.Count) : 0;
        return new()
        {
            Resources = all.GetRange(start, Math.Min(PageSize, all.Count - start)),
            NextCursor = start + PageSize < all.Count ? (start + PageSize).ToString(CultureInfo.InvariantCulture) : null,
        };
    }

    public static ValueTask<ListResourceTemplatesResult> TemplatesAsync(RequestContext<ListResourceTemplatesRequestParams> context, CancellationToken ct) =>
        ValueTask.FromResult(new ListResourceTemplatesResult
        {
            ResourceTemplates =
            [
                new()
                {
                    UriTemplate = DocFiles.Scheme + "{organisation}/{space}/{+path}",
                    Name = "Pinmeld doc",
                    Description = "A doc by path: the organisation and space as in the listed docs (space: general, or a product), then Folder/Title.md.",
                    MimeType = Markdown,
                },
            ],
        });

    public static async ValueTask<ReadResourceResult> ReadAsync(RequestContext<ReadResourceRequestParams> context, CancellationToken ct)
    {
        var services = context.Services!;
        var uri = context.Params?.Uri ?? "";
        if (!await services.GetRequiredService<FeatureSwitches>().IsEnabledAsync(Feature.Docs, ct))
        {
            throw new McpException("Docs are turned off on this server.");
        }

        if (!uri.StartsWith(DocFiles.Scheme, StringComparison.OrdinalIgnoreCase))
        {
            throw new McpException($"Not a Pinmeld doc: {uri}");
        }

        if (uri.Equals(DocWritingTools.SyntaxUri, StringComparison.OrdinalIgnoreCase))
        {
            return new() { Contents = [new TextResourceContents { Uri = DocWritingTools.SyntaxUri, MimeType = Markdown, Text = DocWritingTools.SyntaxText }] };
        }

        var parts = uri[DocFiles.Scheme.Length..].Split('/').Select(Uri.UnescapeDataString).ToArray();
        if (parts.Length < 3)
        {
            throw new McpException("A doc's address is pinmeld://organisation/space/Folder/Title.md.");
        }

        var files = services.GetRequiredService<DocFiles>();
        var orgs = await files.OrganizationsAsync(ct);
        var orgId = DocFiles.Slugs(orgs).Where(s => s.Value.Equals(parts[0], StringComparison.OrdinalIgnoreCase)).Select(s => (Guid?)s.Key).FirstOrDefault()
            ?? throw new McpException("Not found, or you don't have access to it.");
        var docs = await files.ListAsync(orgId, ct);
        var spaces = DocFiles.SpaceSlugs(docs);
        var space = parts[1];
        var projectId = space.Equals("general", StringComparison.OrdinalIgnoreCase) ? (Guid?)null
            : spaces.Where(s => s.Value.Equals(space, StringComparison.OrdinalIgnoreCase)).Select(s => (Guid?)s.Key).FirstOrDefault()
              ?? throw new McpException("Not found, or you don't have access to it.");
        var path = string.Join('/', parts[2..]);
        var key = (path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? path[..^3] : path).ToLowerInvariant();
        var doc = docs.FirstOrDefault(d => d.ProjectId == projectId && d.PathKey == key && DocFiles.Readable(d.Kind))
            ?? throw new McpException("Not found, or you don't have access to it.");
        var text = (await files.TextsAsync([doc], ct)).Select(t => t.Text).FirstOrDefault() ?? "";
        return new() { Contents = [new TextResourceContents { Uri = uri, MimeType = Markdown, Text = text }] };
    }

    /// <summary>
    /// Per connection: the server's instructions, followed by the team's (<see cref="DocFiles.TeamInstructionsAsync"/>). Only
    /// ever on the connection's own copy of the options, so one person's docs never reach another's.
    /// </summary>
    public static async Task ConfigureSessionAsync(HttpContext http, McpServerOptions options, CancellationToken ct)
    {
        if (ReferenceEquals(options, http.RequestServices.GetRequiredService<IOptions<McpServerOptions>>().Value) || !http.Items.ContainsKey(InitializeKey))
        {
            return;
        }

        options.ServerInstructions = PinmeldTools.Instructions + await http.RequestServices.GetRequiredService<DocFiles>().TeamInstructionsAsync(ct);
    }

    private static readonly object InitializeKey = new();

    /// <summary>
    /// Notes whether the request starts a connection (initialize, or server/discover from 2026-07-28), the only time a client reads the instructions: the server is stateless,
    /// so every tool call is a request of its own, and they needn't look the docs up. Runs before the MCP endpoint reads the
    /// body: it glances at its start and leaves it to be read again.
    /// </summary>
    public static async Task NoteInitializeAsync(HttpContext http)
    {
        var request = http.Request;
        if (!HttpMethods.IsPost(request.Method))
        {
            return;
        }

        request.EnableBuffering();
        var buffer = new byte[4096];
        var read = 0;
        while (read < buffer.Length && await request.Body.ReadAsync(buffer.AsMemory(read), http.RequestAborted) is var n and > 0)
        {
            read += n;
        }

        request.Body.Position = 0;
        var start = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
        if (start.Contains("\"initialize\"", StringComparison.Ordinal) || start.Contains("\"server/discover\"", StringComparison.Ordinal))
        {
            http.Items[InitializeKey] = true;
        }
    }
}
