using System.Net;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record AnnouncementDto(Guid Id, Guid? ProjectId, string? ProjectName, string Title, string Body, string? Link, string Tone, string Status, bool Read, bool Dismissable = true);

public sealed record AnnouncementInboxDto(int Unread, List<InboxItemDto> Items, List<AnnouncementDto> Announcements);

/// <summary>Announcements: Admins to the whole organisation, product Managers to their product; scheduled; dismissed per person.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class AnnouncementTests(PinmeldApiFactory factory)
{
    private static async Task<AnnouncementInboxDto> InboxAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri("/api/notifications", UriKind.Relative));
        return await response.ReadAsync<AnnouncementInboxDto>();
    }

    private static async Task<AnnouncementDto> AnnounceAsync(HttpClient client, Guid orgId, object body)
    {
        using var response = await client.PostJsonAsync($"/api/orgs/{orgId}/announcements", body);
        return await response.ReadAsync<AnnouncementDto>(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Admins_announce_to_everyone_and_each_person_dismisses_it_for_themselves()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (ana, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Editor");
        var (ben, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        using var _ana = ana;
        using var _ben = ben;

        using (var refused = await ana.PostJsonAsync($"/api/orgs/{org.Id}/announcements", new { title = "Hello" }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        using (var noTitle = await admin.PostJsonAsync($"/api/orgs/{org.Id}/announcements", new { title = " " }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noTitle.StatusCode);
        }

        using (var badLink = await admin.PostJsonAsync($"/api/orgs/{org.Id}/announcements", new { title = "Hi", link = "javascript:alert(1)" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badLink.StatusCode);
        }

        var before = (await InboxAsync(ana)).Unread;
        var news = await AnnounceAsync(admin, org.Id, new { title = "Maintenance tonight", body = "Back by 10.", tone = "warning", link = "/orgs" });
        Assert.Equal("live", news.Status);

        var anaInbox = await InboxAsync(ana);
        Assert.Equal(before + 1, anaInbox.Unread);
        var shown = Assert.Single(anaInbox.Announcements, a => a.Id == news.Id);
        Assert.False(shown.Read);
        Assert.Equal("warning", shown.Tone);

        await ana.PostJsonAsync("/api/notifications/read", new { ids = new[] { news.Id } }).ExpectAsync(HttpStatusCode.NoContent);
        anaInbox = await InboxAsync(ana);
        Assert.Equal(before, anaInbox.Unread);
        Assert.True(anaInbox.Announcements.Single(a => a.Id == news.Id).Read);

        // Ben still has it, until he marks everything read.
        Assert.False((await InboxAsync(ben)).Announcements.Single(a => a.Id == news.Id).Read);
        await ben.PostJsonAsync("/api/notifications/read", new { all = true }).ExpectAsync(HttpStatusCode.NoContent);
        var benInbox = await InboxAsync(ben);
        Assert.Equal(0, benInbox.Unread);
        Assert.True(benInbox.Announcements.Single(a => a.Id == news.Id).Read);

        // Ended: gone from everyone's inbox, still listed for the admin.
        using (var ended = await admin.PatchJsonAsync($"/api/orgs/{org.Id}/announcements/{news.Id}", new { endNow = true }))
        {
            Assert.Equal("ended", (await ended.ReadAsync<AnnouncementDto>()).Status);
        }

        Assert.DoesNotContain((await InboxAsync(ana)).Announcements, a => a.Id == news.Id);
        using (var list = await admin.GetAsync(new Uri($"/api/orgs/{org.Id}/announcements", UriKind.Relative)))
        {
            Assert.Contains(await list.ReadAsync<List<AnnouncementDto>>(), a => a.Id == news.Id && a.Status == "ended");
        }

        await admin.DeleteAsync(new Uri($"/api/orgs/{org.Id}/announcements/{news.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Announcements_that_cannot_be_dismissed_stay_and_are_never_unread()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (ana, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        using var _ana = ana;

        var before = (await InboxAsync(ana)).Unread;
        var notice = await AnnounceAsync(admin, org.Id, new { title = "Read-only Friday", dismissable = false });
        Assert.False(notice.Dismissable);

        var inbox = await InboxAsync(ana);
        Assert.Equal(before, inbox.Unread);
        Assert.False(inbox.Announcements.Single(a => a.Id == notice.Id).Read);

        await ana.PostJsonAsync("/api/notifications/read", new { ids = new[] { notice.Id } }).ExpectAsync(HttpStatusCode.NoContent);
        await ana.PostJsonAsync("/api/notifications/read", new { all = true }).ExpectAsync(HttpStatusCode.NoContent);
        var still = (await InboxAsync(ana)).Announcements.Single(a => a.Id == notice.Id);
        Assert.False(still.Read);
        Assert.False(still.Dismissable);

        // Made dismissable again: now Ana can close it.
        await admin.PatchJsonAsync($"/api/orgs/{org.Id}/announcements/{notice.Id}", new { dismissable = true }).ExpectAsync(HttpStatusCode.OK);
        Assert.Equal(before + 1, (await InboxAsync(ana)).Unread);
    }

    [Fact]
    public async Task Scheduled_announcements_wait_for_their_start()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (ana, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        using var _ana = ana;

        var later = await AnnounceAsync(admin, org.Id, new { title = "Next week", startsAt = DateTime.UtcNow.AddDays(7), endsAt = DateTime.UtcNow.AddDays(8) });
        Assert.Equal("scheduled", later.Status);
        Assert.DoesNotContain((await InboxAsync(ana)).Announcements, a => a.Id == later.Id);

        using (var backwards = await admin.PatchJsonAsync($"/api/orgs/{org.Id}/announcements/{later.Id}", new { endsAt = DateTime.UtcNow.AddDays(6) }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, backwards.StatusCode);
        }

        using (var past = await admin.PostJsonAsync($"/api/orgs/{org.Id}/announcements", new { title = "Over", endsAt = DateTime.UtcNow.AddMinutes(-1), startsAt = DateTime.UtcNow.AddHours(-1) }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, past.StatusCode);
        }

        using (var now = await admin.PatchJsonAsync($"/api/orgs/{org.Id}/announcements/{later.Id}", new { startsAt = DateTime.UtcNow.AddMinutes(-1) }))
        {
            Assert.Equal("live", (await now.ReadAsync<AnnouncementDto>()).Status);
        }

        Assert.Contains((await InboxAsync(ana)).Announcements, a => a.Id == later.Id);
    }

    [Fact]
    public async Task Product_managers_announce_to_the_people_of_their_product_only()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var website = await Scenario.CreateProjectAsync(admin, org.Id, "Website");
        var other = await Scenario.CreateProjectAsync(admin, org.Id, "Other");
        var (mia, miaMe) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Editor");
        var (ana, anaMe) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        var (out_, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        using var _mia = mia;
        using var _ana = ana;
        using var _out = out_;
        await Scenario.GrantAsync(admin, website.Id, miaMe.Id, "Manager");
        await Scenario.GrantAsync(admin, website.Id, anaMe.Id, "Viewer");

        using (var wholeOrg = await mia.PostJsonAsync($"/api/orgs/{org.Id}/announcements", new { title = "To everyone" }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, wholeOrg.StatusCode);
        }

        using (var notTheirs = await mia.PostJsonAsync($"/api/orgs/{org.Id}/announcements", new { title = "Other", projectId = other.Id }))
        {
            Assert.Equal(HttpStatusCode.NotFound, notTheirs.StatusCode);
        }

        var release = await AnnounceAsync(mia, org.Id, new { title = "Release 2 is out", projectId = website.Id });
        Assert.Equal("Website", release.ProjectName);
        var everyone = await AnnounceAsync(admin, org.Id, new { title = "All hands" });

        Assert.Contains((await InboxAsync(ana)).Announcements, a => a.Id == release.Id);
        Assert.DoesNotContain((await InboxAsync(out_)).Announcements, a => a.Id == release.Id);
        Assert.Contains((await InboxAsync(out_)).Announcements, a => a.Id == everyone.Id);

        // Mia lists and changes only her product's.
        using (var list = await mia.GetAsync(new Uri($"/api/orgs/{org.Id}/announcements", UriKind.Relative)))
        {
            var items = await list.ReadAsync<List<AnnouncementDto>>();
            Assert.Contains(items, a => a.Id == release.Id);
            Assert.DoesNotContain(items, a => a.Id == everyone.Id);
        }

        using (var edit = await mia.PatchJsonAsync($"/api/orgs/{org.Id}/announcements/{everyone.Id}", new { title = "Mine now" }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, edit.StatusCode);
        }

        using (var list = await ana.GetAsync(new Uri($"/api/orgs/{org.Id}/announcements", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        }
    }
}
