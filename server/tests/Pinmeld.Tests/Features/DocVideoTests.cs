using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record DocVideoDto(string Id, string Url, string Embed);

/// <summary>Videos kept with a doc and played in it (<c>![[video:…]]</c>).</summary>
[Collection(ApiTestGroup.Name)]
public sealed class DocVideoTests(PinmeldApiFactory factory)
{
    internal static readonly byte[] WebM = [0x1A, 0x45, 0xDF, 0xA3, .. Enumerable.Range(0, 200).Select(i => (byte)i)];

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid docId, byte[] bytes, string type = "video/webm")
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return await client.PostAsync(new Uri($"/api/docs/{docId}/videos", UriKind.Relative), content);
    }

    private static async Task<Guid> CreateAsync(HttpClient client, Guid orgId, string title, string kind = "doc")
    {
        using var response = await client.PostJsonAsync($"/api/orgs/{orgId}/docs", new { title, kind });
        return (await response.ReadAsync<CopiedDocDto>(HttpStatusCode.Created)).Id;
    }

    [Fact]
    public async Task Editors_add_videos_and_readers_play_them_in_parts()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (ana, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Commenter");
        var (viewer, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        var elsewhere = await Scenario.CreateOrganizationAsync(admin);
        var (outsider, _) = await Scenario.AddMemberAsync(factory, admin, elsewhere.Id, "Commenter");
        using var _o = outsider;
        using var _a = ana;
        using var _v = viewer;
        var docId = await CreateAsync(ana, org.Id, "Walkthrough");

        await UploadAsync(ana, docId, WebM, "video/quicktime").ExpectAsync(HttpStatusCode.UnsupportedMediaType);
        await UploadAsync(ana, docId, "<html>"u8.ToArray()).ExpectAsync(HttpStatusCode.UnsupportedMediaType);
        await UploadAsync(viewer, docId, WebM).ExpectAsync(HttpStatusCode.Forbidden);
        await UploadAsync(outsider, docId, WebM).ExpectAsync(HttpStatusCode.NotFound);
        await UploadAsync(ana, await CreateAsync(ana, org.Id, "Wall", "board"), WebM).ExpectAsync(HttpStatusCode.BadRequest);

        using var uploaded = await UploadAsync(ana, docId, WebM);
        var video = await uploaded.ReadAsync<DocVideoDto>(HttpStatusCode.Created);
        Assert.Equal($"/api/docs/{docId}/videos/{video.Id}", video.Url);
        Assert.Equal($"![[video:{video.Url}]]", video.Embed);

        using (var whole = await viewer.GetAsync(new Uri(video.Url, UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
            Assert.Equal(WebM, await whole.Content.ReadAsByteArrayAsync());
            Assert.Equal("video/webm", whole.Content.Headers.ContentType!.MediaType);
        }

        // Players ask for parts, to skip through.
        using (var request = new HttpRequestMessage(HttpMethod.Get, video.Url))
        {
            request.Headers.Range = new RangeHeaderValue(10, 19);
            using var part = await viewer.SendAsync(request);
            Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
            Assert.Equal(WebM[10..20], await part.Content.ReadAsByteArrayAsync());
        }

        await outsider.GetAsync(new Uri(video.Url, UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        await viewer.GetAsync(new Uri($"/api/docs/{docId}/videos/..%2Fsecret", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);

        await using var scope = factory.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<PinmeldDbContext>().StoredObjects.SingleAsync(o => o.DocId == docId);
        Assert.Equal(("doc.video", (long)WebM.Length, org.Id), (stored.Kind, stored.Size, stored.OrganizationId!.Value));
    }

    [Fact]
    public async Task A_shared_docs_videos_play_for_guests_and_no_others_do()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var docId = await CreateAsync(admin, org.Id, "Launch video");
        using var mine = await UploadAsync(admin, docId, WebM);
        var video = await mine.ReadAsync<DocVideoDto>(HttpStatusCode.Created);
        using var theirs = await UploadAsync(admin, await CreateAsync(admin, org.Id, "Private video"), WebM);
        var other = await theirs.ReadAsync<DocVideoDto>(HttpStatusCode.Created);

        using var shared = await admin.PostJsonAsync("/api/shares", new { kind = "doc", docId });
        var token = SharingTests.TokenOf(await shared.ReadAsync<ShareDto>(HttpStatusCode.Created));
        using var guest = factory.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });

        await guest.GetAsync(new Uri(video.Url, UriKind.Relative)).ExpectAsync(HttpStatusCode.Unauthorized);
        using (var seen = await guest.GetAsync(new Uri($"/api/public/shares/{token}/videos/{video.Id}", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, seen.StatusCode);
            Assert.Equal(WebM, await seen.Content.ReadAsByteArrayAsync());
        }

        await guest.GetAsync(new Uri($"/api/public/shares/{token}/videos/{other.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_docs_copy_gets_its_own_videos_and_its_text_points_at_them()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var docId = await CreateAsync(admin, org.Id, "Video spec");
        using var uploaded = await UploadAsync(admin, docId, WebM);
        var video = await uploaded.ReadAsync<DocVideoDto>(HttpStatusCode.Created);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var author = await scope.ServiceProvider.GetRequiredService<PinmeldDbContext>().Docs.Where(d => d.Id == docId).Select(d => d.CreatedByUserId).SingleAsync();
            await scope.ServiceProvider.GetRequiredService<DocText>().EditAsync(docId, author, before => [new TextEdit(0, before.Length, $"See {video.Embed}")], default);
        }

        using var copied = await admin.PostJsonAsync($"/api/docs/{docId}/copy", new { folder = "" });
        var copy = await copied.ReadAsync<CopiedDocDto>(HttpStatusCode.Created);
        var copyUrl = $"/api/docs/{copy.Id}/videos/{video.Id}";
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.Equal($"See ![[video:{copyUrl}]]", await scope.ServiceProvider.GetRequiredService<DocText>().ReadAsync(copy.Id, default));
        }

        using var played = await admin.GetAsync(new Uri(copyUrl, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, played.StatusCode);
        Assert.Equal(WebM, await played.Content.ReadAsByteArrayAsync());
    }
}
