using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record CopiedDocDto(Guid Id, string Folder, string Title, List<string> Tags, string? Icon, string? Color, string Kind, Guid? ProjectId);

public sealed record TemplateDocDto(Guid Id, string Title, bool IsTemplate, bool IsLocked, bool CanEdit);

public sealed record TemplateTreeDocDto(Guid Id, string Title, bool IsTemplate);

public sealed record TemplateTreeDto(List<TemplateTreeDocDto> Docs);

public sealed record CopyRevisionDto(string Action, Guid? CopiedFromDocId, string? CopiedFromTitle, bool FromTemplate);

/// <summary>Duplicating docs and boards, and templates: docs marked to be copied into new ones.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class DocCopyTests(PinmeldApiFactory factory)
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52, 1, 2, 3];

    private static async Task<CopiedDocDto> CreateAsync(HttpClient client, Guid orgId, string title, string kind = "doc", string folder = "")
    {
        using var response = await client.PostJsonAsync($"/api/orgs/{orgId}/docs", new { title, kind, folder });
        return await response.ReadAsync<CopiedDocDto>(HttpStatusCode.Created);
    }

    private static Task<HttpResponseMessage> CopyAsync(HttpClient client, Guid docId, string? title = null, string folder = "", Guid? projectId = null) =>
        client.PostJsonAsync($"/api/docs/{docId}/copy", new { title, folder, projectId });

    /// <summary>Sets a doc's text on the server, as the docs hub would.</summary>
    private async Task WriteAsync(Guid docId, string markdown)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var text = scope.ServiceProvider.GetRequiredService<DocText>();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        var author = await db.Docs.Where(d => d.Id == docId).Select(d => d.CreatedByUserId).SingleAsync();
        await text.EditAsync(docId, author, before => [new TextEdit(0, before.Length, markdown)], default);
    }

    private async Task<string?> ReadAsync(Guid docId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DocText>().ReadAsync(docId, default);
    }

    private static async Task<CopyRevisionDto> CreatedEntryAsync(HttpClient client, Guid docId)
    {
        using var response = await client.GetAsync(new Uri($"/api/docs/{docId}/history", UriKind.Relative));
        return Assert.Single(await response.ReadAsync<List<CopyRevisionDto>>(), r => r.Action == "created");
    }

    [Fact]
    public async Task Duplicating_copies_the_text_icon_and_tags_under_a_free_title()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (ana, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Commenter");
        var (viewer, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        using var _ana = ana;
        using var _viewer = viewer;
        var doc = await CreateAsync(ana, org.Id, "Retro notes", folder: "Team");
        await ana.PutJsonAsync($"/api/docs/{doc.Id}/appearance", new { icon = "book-open", color = "#ff0000" }).ExpectAsync(HttpStatusCode.OK);
        await WriteAsync(doc.Id, "# Retro\n\nWhat went well #retro\n");

        using (var first = await CopyAsync(ana, doc.Id, folder: "Team"))
        {
            var copy = await first.ReadAsync<CopiedDocDto>(HttpStatusCode.Created);
            Assert.Equal("Retro notes (copy)", copy.Title);
            Assert.Equal("Team", copy.Folder);
            Assert.Equal("book-open", copy.Icon);
            Assert.Equal("#ff0000", copy.Color);
            Assert.Equal(["retro"], copy.Tags);
            Assert.Equal("# Retro\n\nWhat went well #retro\n", await ReadAsync(copy.Id));
            // History says what it's a copy of.
            Assert.Equal(new CopyRevisionDto("created", doc.Id, "Retro notes", false), await CreatedEntryAsync(ana, copy.Id));
        }

        using (var second = await CopyAsync(ana, doc.Id, folder: "Team"))
        {
            Assert.Equal("Retro notes (copy) 2", (await second.ReadAsync<CopiedDocDto>(HttpStatusCode.Created)).Title);
        }

        // The original is untouched; viewers can't add docs, so they can't copy one either.
        Assert.Equal("# Retro\n\nWhat went well #retro\n", await ReadAsync(doc.Id));
        await CopyAsync(viewer, doc.Id).ExpectAsync(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Templates_are_marked_listed_and_copied_into_new_docs()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (ana, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Commenter");
        var (viewer, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        using var _ana = ana;
        using var _viewer = viewer;
        var template = await CreateAsync(ana, org.Id, "Meeting notes", folder: "Templates");
        await WriteAsync(template.Id, "## Agenda\n\n## Actions\n");

        await viewer.PutJsonAsync($"/api/docs/{template.Id}/template", new { isTemplate = true }).ExpectAsync(HttpStatusCode.Forbidden);
        using (var marked = await ana.PutJsonAsync($"/api/docs/{template.Id}/template", new { isTemplate = true }))
        {
            Assert.True((await marked.ReadAsync<TemplateDocDto>()).IsTemplate);
        }

        using (var tree = await viewer.GetAsync(new Uri($"/api/orgs/{org.Id}/docs", UriKind.Relative)))
        {
            Assert.True((await tree.ReadAsync<TemplateTreeDto>()).Docs.Single(d => d.Id == template.Id).IsTemplate);
        }

        using var created = await CopyAsync(ana, template.Id, "Standup 12 May", "Meetings");
        var standup = await created.ReadAsync<CopiedDocDto>(HttpStatusCode.Created);
        Assert.Equal("Meetings", standup.Folder);
        Assert.Equal("## Agenda\n\n## Actions\n", await ReadAsync(standup.Id));
        Assert.Equal(new CopyRevisionDto("created", template.Id, "Meeting notes", true), await CreatedEntryAsync(ana, standup.Id));
        // Docs made from scratch say nothing of the kind.
        Assert.Equal(new CopyRevisionDto("created", null, null, false), await CreatedEntryAsync(ana, template.Id));
        // The new doc is an ordinary one.
        using (var info = await ana.GetAsync(new Uri($"/api/docs/{standup.Id}", UriKind.Relative)))
        {
            var doc = await info.ReadAsync<TemplateDocDto>();
            Assert.False(doc.IsTemplate);
            Assert.True(doc.CanEdit);
        }

        // Kanbans keep their tasks elsewhere, so they can't be templates or copied.
        var kanban = await CreateAsync(ana, org.Id, $"Roadmap {Guid.NewGuid():N}", "kanban");
        await ana.PutJsonAsync($"/api/docs/{kanban.Id}/template", new { isTemplate = true }).ExpectAsync(HttpStatusCode.BadRequest);
        await CopyAsync(ana, kanban.Id).ExpectAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_boards_copy_gets_its_own_copy_of_each_picture()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var board = await CreateAsync(admin, org.Id, "Moodboard", "board");
        var content = new ByteArrayContent(Png);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        using var uploaded = await admin.PostAsync(new Uri($"/api/boards/{board.Id}/media", UriKind.Relative), content);
        var media = await uploaded.ReadAsync<BoardMediaDto>(HttpStatusCode.Created);

        using var copied = await CopyAsync(admin, board.Id);
        var copy = await copied.ReadAsync<CopiedDocDto>(HttpStatusCode.Created);
        Assert.Equal("board", copy.Kind);
        using (var image = await admin.GetAsync(new Uri($"/api/boards/{copy.Id}/media/{media.Id}", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, image.StatusCode);
            Assert.Equal(Png, await image.Content.ReadAsByteArrayAsync());
        }

        // Deleting the original leaves the copy's picture where it is.
        await admin.DeleteAsync(new Uri($"/api/docs/{board.Id}?version=1", UriKind.Relative)).ExpectAsync(HttpStatusCode.NoContent);
        using var still = await admin.GetAsync(new Uri($"/api/boards/{copy.Id}/media/{media.Id}", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, still.StatusCode);
    }
}
