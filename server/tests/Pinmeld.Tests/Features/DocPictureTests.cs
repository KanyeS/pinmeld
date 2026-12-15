using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record DocPictureDto(string Id, string Url);

/// <summary>Pictures in docs, kept as files instead of data: URLs in the text; and older history thinned out.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class DocPictureTests(PinmeldApiFactory factory)
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52, 1, 2, 3];

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid docId, byte[] bytes, string type = "image/png")
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return await client.PostAsync(new Uri($"/api/docs/{docId}/pictures", UriKind.Relative), content);
    }

    private static async Task<Guid> CreateAsync(HttpClient client, Guid orgId, string title, string kind = "doc")
    {
        using var response = await client.PostJsonAsync($"/api/orgs/{orgId}/docs", new { title, kind });
        return (await response.ReadAsync<CopiedDocDto>(HttpStatusCode.Created)).Id;
    }

    private async Task WriteAsync(Guid docId, string markdown)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        var author = await db.Docs.Where(d => d.Id == docId).Select(d => d.CreatedByUserId).SingleAsync();
        await scope.ServiceProvider.GetRequiredService<DocText>().EditAsync(docId, author, before => [new TextEdit(0, before.Length, markdown)], default);
    }

    [Fact]
    public async Task Editors_add_pictures_and_readers_see_them()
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
        var docId = await CreateAsync(ana, org.Id, "Plan");

        // Only pictures, only real ones, and only by someone who can edit.
        using (var notPicture = await UploadAsync(ana, docId, "<html>"u8.ToArray(), "text/html"))
        {
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, notPicture.StatusCode);
        }

        using (var fake = await UploadAsync(ana, docId, "not a png"u8.ToArray()))
        {
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, fake.StatusCode);
        }

        using (var byViewer = await UploadAsync(viewer, docId, Png))
        {
            Assert.Equal(HttpStatusCode.Forbidden, byViewer.StatusCode);
        }

        using var uploaded = await UploadAsync(ana, docId, Png);
        var picture = await uploaded.ReadAsync<DocPictureDto>(HttpStatusCode.Created);
        Assert.Equal($"/api/docs/{docId}/pictures/{picture.Id}", picture.Url);

        EntityTagHeaderValue etag;
        using (var seen = await viewer.GetAsync(new Uri(picture.Url, UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, seen.StatusCode);
            Assert.Equal(Png, await seen.Content.ReadAsByteArrayAsync());
            Assert.Equal("image/png", seen.Content.Headers.ContentType!.MediaType);
            Assert.Contains("immutable", seen.Headers.CacheControl!.ToString());
            Assert.Equal("nosniff", seen.Headers.GetValues("X-Content-Type-Options").Single());
            etag = seen.Headers.ETag!;
        }

        using (var request = new HttpRequestMessage(HttpMethod.Get, picture.Url))
        {
            request.Headers.IfNoneMatch.Add(etag);
            using var again = await viewer.SendAsync(request);
            Assert.Equal(HttpStatusCode.NotModified, again.StatusCode);
        }

        await outsider.GetAsync(new Uri(picture.Url, UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        await viewer.GetAsync(new Uri($"/api/docs/{docId}/pictures/..%2Fsecret", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);

        // Boards keep theirs their own way.
        var boardId = await CreateAsync(ana, org.Id, "Moodboard", "board");
        using var onBoard = await UploadAsync(ana, boardId, Png);
        Assert.Equal(HttpStatusCode.BadRequest, onBoard.StatusCode);

        // Counted as the organisation's storage.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        var stored = await db.StoredObjects.SingleAsync(o => o.DocId == docId);
        Assert.Equal(("doc.image", (long)Png.Length, org.Id), (stored.Kind, stored.Size, stored.OrganizationId!.Value));
    }

    [Fact]
    public async Task A_shared_docs_pictures_show_to_guests_and_no_others()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var docId = await CreateAsync(admin, org.Id, "Launch notes");
        var otherId = await CreateAsync(admin, org.Id, "Private");
        using var mine = await UploadAsync(admin, docId, Png);
        var picture = await mine.ReadAsync<DocPictureDto>(HttpStatusCode.Created);
        using var theirs = await UploadAsync(admin, otherId, Png);
        var other = await theirs.ReadAsync<DocPictureDto>(HttpStatusCode.Created);

        using var shared = await admin.PostJsonAsync("/api/shares", new { kind = "doc", docId });
        var token = SharingTests.TokenOf(await shared.ReadAsync<ShareDto>(HttpStatusCode.Created));
        using var guest = factory.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });

        await guest.GetAsync(new Uri(picture.Url, UriKind.Relative)).ExpectAsync(HttpStatusCode.Unauthorized);
        using (var seen = await guest.GetAsync(new Uri($"/api/public/shares/{token}/pictures/{picture.Id}", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, seen.StatusCode);
            Assert.Equal(Png, await seen.Content.ReadAsByteArrayAsync());
        }

        // Another doc's picture isn't the shared doc's.
        await guest.GetAsync(new Uri($"/api/public/shares/{token}/pictures/{other.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_docs_copy_gets_its_own_pictures_and_its_text_points_at_them()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var docId = await CreateAsync(admin, org.Id, "Spec");
        using var uploaded = await UploadAsync(admin, docId, Png);
        var picture = await uploaded.ReadAsync<DocPictureDto>(HttpStatusCode.Created);
        await WriteAsync(docId, $"Before ![a]({picture.Url}) and again ![b]({picture.Url}) after");

        using var copied = await admin.PostJsonAsync($"/api/docs/{docId}/copy", new { folder = "" });
        var copy = await copied.ReadAsync<CopiedDocDto>(HttpStatusCode.Created);
        var copyUrl = $"/api/docs/{copy.Id}/pictures/{picture.Id}";
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var text = await scope.ServiceProvider.GetRequiredService<DocText>().ReadAsync(copy.Id, default);
            Assert.Equal($"Before ![a]({copyUrl}) and again ![b]({copyUrl}) after", text);
        }

        // Deleting the original leaves the copy's picture.
        int version;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            version = await scope.ServiceProvider.GetRequiredService<PinmeldDbContext>().Docs.Where(d => d.Id == docId).Select(d => d.Version).SingleAsync();
        }

        await admin.DeleteAsync(new Uri($"/api/docs/{docId}?version={version}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NoContent);
        using var still = await admin.GetAsync(new Uri(copyUrl, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, still.StatusCode);
        Assert.Equal(Png, await still.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Older_history_is_thinned_to_each_persons_last_edit_of_each_hour_then_day()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var docId = await CreateAsync(admin, org.Id, "Diary");
        var (ben, benMe) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Commenter");
        ben.Dispose();
        var benId = benMe.Id;

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        var doc = await db.Docs.SingleAsync(d => d.Id == docId);
        // Far from now, so other tests' docs don't come into it; a fixed "now" makes the buckets exact.
        var now = new DateTime(2040, 6, 20, 12, 0, 0, DateTimeKind.Utc);
        DocRevision Entry(DateTime at, string action = DocActions.Edited, Guid? actor = null) => new()
        {
            DocId = docId, OrganizationId = org.Id, Version = 1, Action = action, ActorUserId = actor ?? doc.CreatedByUserId,
            OccurredAt = at, Folder = "", Title = "Diary", Content = $"at {at:O}",
        };

        var lastHour = new DateTime(2040, 6, 20, 11, 0, 0, DateTimeKind.Utc);
        var threeDaysAgo = new DateTime(2040, 6, 17, 9, 0, 0, DateTimeKind.Utc);
        var tenDaysAgo = new DateTime(2040, 6, 10, 9, 0, 0, DateTimeKind.Utc);
        List<DocRevision> entries =
        [
            Entry(lastHour.AddMinutes(5)), Entry(lastHour.AddMinutes(10)), // under a day old: all kept
            Entry(threeDaysAgo.AddMinutes(5)), Entry(threeDaysAgo.AddMinutes(10)), Entry(threeDaysAgo.AddMinutes(50)), // one hour: last kept
            Entry(threeDaysAgo.AddMinutes(20), actor: benId), // someone else's: kept
            Entry(threeDaysAgo.AddHours(2)), // another hour: kept
            Entry(tenDaysAgo), Entry(tenDaysAgo.AddHours(3)), Entry(tenDaysAgo.AddHours(5)), // one day: last kept
            Entry(tenDaysAgo.AddHours(1), DocActions.Renamed), // not an edit: kept
        ];
        db.DocRevisions.AddRange(entries);
        await db.SaveChangesAsync();

        Assert.Equal(4, await DocHistoryThinning.ThinAsync(db, now, default));
        var left = await db.DocRevisions.AsNoTracking().Where(r => r.DocId == docId && r.OccurredAt.Year == 2040).Select(r => r.Content).ToListAsync();
        string[] kept =
        [
            $"at {lastHour.AddMinutes(5):O}", $"at {lastHour.AddMinutes(10):O}",
            $"at {threeDaysAgo.AddMinutes(50):O}", $"at {threeDaysAgo.AddMinutes(20):O}", $"at {threeDaysAgo.AddHours(2):O}",
            $"at {tenDaysAgo.AddHours(5):O}", $"at {tenDaysAgo.AddHours(1):O}",
        ];
        Assert.Equal(kept.Order(), left.Order());

        // Run again: nothing more to do.
        Assert.Equal(0, await DocHistoryThinning.ThinAsync(db, now, default));
    }
}
