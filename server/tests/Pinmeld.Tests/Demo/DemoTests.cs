using System.Net;
using System.Text.Json;
using Pinmeld.Api.Demo;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Features.Media;
using Pinmeld.Domain.Settings;
using Pinmeld.Tests.Features;
using Pinmeld.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Pinmeld.Tests.Demo;

public sealed record LockedKindsDocDto(Guid Id, string Title, string Kind, bool IsLocked);

public sealed record LockedKindsTreeDto(List<LockedKindsDocDto> Docs);

/// <summary>A server with <c>Pinmeld:Demo</c> on, small daily limits, and a practice page of its own.</summary>
public sealed class DemoApiFactory : PinmeldApiFactory
{
    public const string PracticePage = "https://practice.test/try/";

    protected override IReadOnlyDictionary<string, string> ExtraSettings => new Dictionary<string, string>
    {
        ["Pinmeld:Demo:Enabled"] = "true",
        ["Pinmeld:Demo:PracticePages"] = PracticePage,
        ["Pinmeld:Demo:CommentsPerDay"] = "3",
        ["Pinmeld:Demo:DocsPerDay"] = "3",
    };

    /// <summary>How many of the next files stored fail, as if the server had run out of memory.</summary>
    internal FailingMediaStore.Switch Media { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services => services.AddSingleton<IMediaStore>(sp =>
            new FailingMediaStore(ActivatorUtilities.CreateInstance<DiskMediaStore>(sp), Media)));
    }
}

/// <summary>The disk store, except that storing a file can be made to fail.</summary>
internal sealed class FailingMediaStore(IMediaStore inner, FailingMediaStore.Switch fail) : IMediaStore
{
    internal sealed class Switch
    {
        public int Failures { get; set; }
    }

    public Task PutAsync(string key, Stream content, string contentType, CancellationToken ct)
    {
        if (fail.Failures > 0)
        {
            fail.Failures--;
            throw new InsufficientMemoryException("No memory left (a test).");
        }

        return inner.PutAsync(key, content, contentType, ct);
    }

    public Task<MediaFile?> GetAsync(string key, long? from, long? to, CancellationToken ct) => inner.GetAsync(key, from, to, ct);

    public Task DeleteAsync(string key, CancellationToken ct) => inner.DeleteAsync(key, ct);

    public IAsyncEnumerable<(string Key, long Size, DateTime Modified)> ListAsync(string prefix, CancellationToken ct) => inner.ListAsync(prefix, ct);
}

/// <summary>The real time, but waits end at once; <see cref="Waits"/> has how long they'd have been.</summary>
internal sealed class ImpatientClock : TimeProvider
{
    public List<TimeSpan> Waits { get; } = [];

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (dueTime != Timeout.InfiniteTimeSpan)
        {
            Waits.Add(dueTime);
            dueTime = TimeSpan.Zero;
        }

        return base.CreateTimer(callback, state, dueTime, period);
    }
}

[CollectionDefinition(Name, DisableParallelization = true)] // its own server: two starting at once trip over the shared bootstrap logger
public sealed class DemoTestGroup : ICollectionFixture<DemoApiFactory>
{
    public const string Name = "demo";
}

[Collection(DemoTestGroup.Name)]
public sealed class DemoTests(DemoApiFactory factory)
{
    private const string Practice = DemoApiFactory.PracticePage;

    [Fact]
    public async Task Anyone_can_sign_in_and_comment_on_the_practice_page()
    {
        var (visitor, me) = await VisitorAsync();

        Assert.Contains(me.Organizations, o => o.Id == DemoPolicy.OrganizationId);
        using var projects = await visitor.GetAsync(new Uri("/api/live/projects", UriKind.Relative));
        var product = Assert.Single(await projects.ReadAsync<List<LiveProjectDto>>(), p => p.Id == DemoPolicy.ProductId);
        Assert.True(product.CanComment);

        using var created = await CommentAsync(visitor, Practice + "#pricing", "The price looks wrong here");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    [Fact]
    public async Task Everyone_gets_the_demo_notice_as_an_announcement_they_cannot_dismiss()
    {
        var (visitor, _) = await VisitorAsync();
        using var response = await visitor.GetAsync(new Uri("/api/notifications", UriKind.Relative));
        var notice = Assert.Single((await response.ReadAsync<AnnouncementInboxDto>()).Announcements, a => a.Title == DemoSeeder.NoticeTitle);
        Assert.False(notice.Dismissable);
        Assert.Contains("reset every day", notice.Body);
        Assert.Equal(Practice, notice.Link);
    }

    [Fact]
    public async Task Comments_only_go_on_the_practice_page_and_never_freehand()
    {
        var (visitor, _) = await VisitorAsync();

        await ExpectRefusedAsync(await CommentAsync(visitor, "https://example.com/", "Hello"), "practice page");
        await ExpectRefusedAsync(await CommentAsync(visitor, Practice, "Look", kind: "Ink"), "drawing");
    }

    [Fact]
    public async Task Blocked_words_are_refused_wherever_people_write()
    {
        var (visitor, _) = await VisitorAsync();
        await ExpectRefusedAsync(await CommentAsync(visitor, Practice, "this is sh1t"), "friendly");

        using var ok = await CommentAsync(visitor, Practice, "Nice page");
        var commentId = (await ok.ReadAsync<JsonElement>(HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await ExpectRefusedAsync(await visitor.PostJsonAsync($"/api/annotations/{commentId}/replies", new { body = "f u c k" }), "friendly");
        await ExpectRefusedAsync(await visitor.PostJsonAsync($"/api/orgs/{DemoPolicy.OrganizationId}/docs", new { title = "bitches" }), "friendly");
        await ExpectRefusedAsync(await CommentAsync(visitor, Practice, "![look](https://example.com/x.png)"), "Pictures");

        // Ordinary words that contain blocked ones are fine.
        using var fine = await CommentAsync(visitor, Practice, "Assign the class to Scunthorpe's assistant");
        Assert.Equal(HttpStatusCode.Created, fine.StatusCode);
    }

    [Fact]
    public async Task Links_to_other_websites_are_refused_however_they_are_written()
    {
        var (visitor, _) = await VisitorAsync();
        await ExpectRefusedAsync(await CommentAsync(visitor, Practice, "see https://evil.example/page"), "Links");
        await ExpectRefusedAsync(await CommentAsync(visitor, Practice, "go to www.spam.test"), "Links");
        await ExpectRefusedAsync(await CommentAsync(visitor, Practice, "cheap stuff at deals.com"), "Links");
        await ExpectRefusedAsync(await CommentAsync(visitor, Practice, "[click](http://x.io)"), "Links");
        await ExpectRefusedAsync(await CommentAsync(visitor, Practice, "mail me: someone@gmail.com"), "Links");
        await ExpectRefusedAsync(await visitor.PatchJsonAsync("/api/me", new { preferredName = "visit spam.net" }), "guest");
        using var own = await CommentAsync(visitor, Practice, $"Also see {Practice} and https://demo.pinmeld.online/docs and pinmeld.online");
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);
        using var code = await CommentAsync(visitor, Practice, "Node.js crashes in index.html at v1.2.3, e.g. see README.md");
        Assert.Equal(HttpStatusCode.Created, code.StatusCode);

        // Replies too.
        using var ok = await CommentAsync(visitor, Practice, "Nice page");
        var commentId = (await ok.ReadAsync<JsonElement>(HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await ExpectRefusedAsync(await visitor.PostJsonAsync($"/api/annotations/{commentId}/replies", new { body = "https://bad.example" }), "Links");
    }

    [Fact]
    public async Task Each_person_gets_so_many_comments_a_day()
    {
        var (visitor, _) = await VisitorAsync();
        for (var i = 0; i < 3; i++)
        {
            using var created = await CommentAsync(visitor, Practice, $"Comment {i}");
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        await ExpectRefusedAsync(await CommentAsync(visitor, Practice, "One too many"), "limit of 3 comments");

        // Someone else still has theirs.
        var (other, _) = await VisitorAsync();
        using var theirs = await CommentAsync(other, Practice, "Mine");
        Assert.Equal(HttpStatusCode.Created, theirs.StatusCode);
    }

    [Fact]
    public async Task Apps_are_told_about_the_demo_and_uploads_are_off()
    {
        var (visitor, _) = await VisitorAsync();
        using var response = await visitor.GetAsync(new Uri("/api/features", UriKind.Relative));
        var features = await response.ReadAsync<JsonElement>();
        Assert.False(features.GetProperty("bugContext").GetBoolean());
        Assert.False(features.GetProperty("sharing").GetBoolean());
        Assert.False(features.GetProperty("mcp").GetBoolean());
        Assert.True(features.GetProperty("docs").GetBoolean());
        var demo = features.GetProperty("demo");
        Assert.Equal(Practice, demo.GetProperty("practicePages")[0].GetString());
        Assert.True(demo.GetProperty("limited").GetBoolean());

        using var created = await visitor.PostJsonAsync($"/api/orgs/{DemoPolicy.OrganizationId}/docs", new { title = "Practice board", kind = "board" });
        var board = await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created);
        using var upload = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47]);
        upload.Headers.ContentType = new("image/png");
        using var uploaded = await visitor.PostAsync(new Uri($"/api/boards/{board.Id}/media", UriKind.Relative), upload);
        Assert.Equal(HttpStatusCode.Forbidden, uploaded.StatusCode);

        // Feeds in docs fetch other sites, like link previews.
        using var feed = await visitor.GetAsync(new Uri($"/api/orgs/{DemoPolicy.OrganizationId}/feed?url=https%3A%2F%2Fexample.com%2Ffeed.xml", UriKind.Relative));
        Assert.Equal(HttpStatusCode.Forbidden, feed.StatusCode);
    }

    [Fact]
    public async Task Visitors_see_the_sample_captures_but_cannot_add_their_own()
    {
        var (visitor, _) = await VisitorAsync();
        Guid buy;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Pinmeld.Infrastructure.Persistence.PinmeldDbContext>();
            buy = db.Annotations.Single(a => a.OrganizationId == DemoPolicy.OrganizationId && a.Body.StartsWith("This button doesn't")).Id;
            Assert.True(db.AnnotationContexts.Any(c => c.AnnotationId == buy && c.Console.Contains("TypeError")));
        }

        using (var screenshot = await visitor.GetAsync(new Uri($"/api/annotations/{buy}/screenshot", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, screenshot.StatusCode);
            Assert.Equal("image/jpeg", screenshot.Content.Headers.ContentType?.MediaType);
        }

        using (var video = await visitor.GetAsync(new Uri($"/api/annotations/{buy}/media/video", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, video.StatusCode);
            Assert.Equal("video/webm", video.Content.Headers.ContentType?.MediaType);
            Assert.True((await video.Content.ReadAsByteArrayAsync()).Length > 100_000);
        }

        await visitor.GetAsync(new Uri($"/api/annotations/{buy}/media/fullpage", UriKind.Relative)).ExpectAsync(HttpStatusCode.OK);

        // Capturing is still off: a visitor's own screenshot is refused.
        using var picture = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0]);
        picture.Headers.ContentType = new("image/jpeg");
        using var put = await visitor.PutAsync(new Uri($"/api/annotations/{buy}/screenshot", UriKind.Relative), picture);
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
    }

    [Fact]
    public async Task The_extension_can_sign_in_to_a_demo_server()
    {
        // Signing in stores the extension's redirect address in OpenIddict's records, which the link rule mustn't refuse.
        var (visitor, _) = await VisitorAsync();
        var verifier = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var challenge = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)));
        var url = Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString("/connect/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = "pinmeld-extension", ["redirect_uri"] = PinmeldApiFactory.ExtensionRedirectUri, ["response_type"] = "code",
            ["scope"] = "openid email profile offline_access", ["code_challenge"] = challenge, ["code_challenge_method"] = "S256", ["state"] = "s",
        });
        using var authorize = await visitor.GetAsync(new Uri(url, UriKind.Relative));
        Assert.Equal(HttpStatusCode.Redirect, authorize.StatusCode);
        var code = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(authorize.Headers.Location!.Query)["code"].ToString();

        using var client = factory.CreateClient();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = PinmeldApiFactory.ExtensionRedirectUri,
            ["client_id"] = "pinmeld-extension", ["code_verifier"] = verifier,
        });
        using var token = await client.PostAsync(new Uri("/connect/token", UriKind.Relative), form);
        var accessToken = (await token.ReadAsync<JsonElement>()).GetProperty("access_token").GetString();

        client.DefaultRequestHeaders.Authorization = new("Bearer", accessToken);
        using var created = await CommentAsync(client, Practice, "From the extension");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    [Fact]
    public async Task Instance_administrators_are_not_limited()
    {
        await DemoReadyAsync();
        var admin = await factory.SignInAsAdminAsync();
        using var created = await CommentAsync(admin, "https://example.com/", "Admins can comment anywhere, even freehand", kind: "Ink");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    [Fact]
    public async Task Live_doc_edits_that_add_blocked_words_pictures_or_links_are_refused()
    {
        var (visitor, _) = await VisitorAsync();
        using var created = await visitor.PostJsonAsync($"/api/orgs/{DemoPolicy.OrganizationId}/docs", new { title = "Practice notes" });
        var doc = await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created);

        await using var probe = await DocsProbe.ConnectAsync(factory, visitor);
        await probe.OpenAsync(doc.Id);
        using var ydoc = new YDotNet.Document.Doc();
        var text = ydoc.Text("content");

        Assert.Equal(1, await probe.UpdateAsync(doc.Id, Insert(ydoc, text, "Hello there. ")));

        var refused = await Assert.ThrowsAsync<HubException>(() => probe.UpdateAsync(doc.Id, Insert(ydoc, text, "you sh!t")));
        Assert.Contains(DemoDocGuard.RefusalPrefix, refused.Message, StringComparison.Ordinal);

        // A fresh editor, without the refused text, carries on; a picture is refused the same way.
        using var fresh = new YDotNet.Document.Doc();
        var freshText = fresh.Text("content");
        await using var again = await DocsProbe.ConnectAsync(factory, visitor);
        var opened = await again.OpenAsync(doc.Id, clientId: 2);
        Apply(fresh, opened);
        Assert.DoesNotContain("sh!t", Read(fresh, freshText), StringComparison.Ordinal);
        await Assert.ThrowsAsync<HubException>(() => again.UpdateAsync(doc.Id, Insert(fresh, freshText, "![x](https://example.com/a.png)")));

        await using var third = await DocsProbe.ConnectAsync(factory, visitor);
        using var linkDoc = new YDotNet.Document.Doc();
        var linkText = linkDoc.Text("content");
        Apply(linkDoc, await third.OpenAsync(doc.Id, clientId: 3));
        var link = await Assert.ThrowsAsync<HubException>(() => third.UpdateAsync(doc.Id, Insert(linkDoc, linkText, " visit https://spam.example")));
        Assert.Contains("Links", link.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_reset_wipes_what_people_made_and_puts_the_samples_back()
    {
        var (visitor, _) = await VisitorAsync();
        using var created = await CommentAsync(visitor, Practice, "Made before the reset");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var admin = await factory.SignInAsAdminAsync();
        await admin.PostJsonAsync("/api/admin/demo/reset", new { }).ExpectAsync(HttpStatusCode.NoContent);

        using var page = await visitor.GetAsync(new Uri($"/api/live/annotations?url={Uri.EscapeDataString(Practice)}", UriKind.Relative));
        var bodies = (await page.ReadAsync<JsonElement>()).EnumerateArray()
            .SelectMany(p => p.GetProperty("annotations").EnumerateArray()).Select(a => a.GetProperty("body").GetString()).ToList();
        Assert.DoesNotContain("Made before the reset", bodies);
        Assert.Equal(4, bodies.Count);

        // They're still in the demo, and their daily count started again.
        using var projects = await visitor.GetAsync(new Uri("/api/live/projects", UriKind.Relative));
        Assert.Contains(await projects.ReadAsync<List<LiveProjectDto>>(), p => p.Id == DemoPolicy.ProductId && p.CanComment);
        using var docs = await visitor.GetAsync(new Uri($"/api/orgs/{DemoPolicy.OrganizationId}/docs", UriKind.Relative));
        var tree = await docs.ReadAsync<DocTreeDto>();
        Assert.Contains(tree.Docs, d => d.Title == "Welcome to the Pinmeld demo");
        Assert.Contains(tree.Docs, d => d.Title == "Demo roadmap" && d.Kind == "kanban");
    }

    [Fact]
    public async Task A_reset_that_fails_partway_is_tried_again_until_the_samples_are_back()
    {
        await DemoReadyAsync();
        var (service, clock) = ResetService();
        factory.Media.Failures = 2;

        await service.BuildAsync(DateTime.UtcNow, CancellationToken.None);

        Assert.Equal(DemoResetService.RetryAfter[..2], clock.Waits);
        Assert.Equal((4, true, true), await SamplesAsync());
    }

    [Fact]
    public async Task A_demo_left_partly_built_is_built_again_at_the_next_start_and_a_whole_one_is_left_alone()
    {
        await DemoReadyAsync();
        var (service, clock) = ResetService();
        factory.Media.Failures = 1 + DemoResetService.RetryAfter.Length;
        await service.BuildAsync(DateTime.UtcNow, CancellationToken.None);
        Assert.Equal(DemoResetService.RetryAfter, clock.Waits);
        Assert.Equal((4, false, false), await SamplesAsync()); // the organisation and comments are there, but no docs

        await service.BuildAsync(DateTime.MinValue, CancellationToken.None); // as when the server starts
        Assert.Equal((4, true, true), await SamplesAsync());

        var (visitor, _) = await VisitorAsync();
        using var created = await CommentAsync(visitor, Practice, "Still here after a restart");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        await service.BuildAsync(DateTime.MinValue, CancellationToken.None);
        Assert.Equal((5, true, true), await SamplesAsync());
    }

    private (DemoResetService Service, ImpatientClock Clock) ResetService()
    {
        var clock = new ImpatientClock();
        return (new DemoResetService(factory.Services.GetRequiredService<DemoPolicy>(), factory.Services.GetRequiredService<IServiceScopeFactory>(),
            clock, NullLogger<DemoResetService>.Instance), clock);
    }

    /// <summary>What the demo holds now: its comments, whether the sample docs are there, and whether it's marked as built.</summary>
    private async Task<(int Comments, bool Docs, bool Built)> SamplesAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Pinmeld.Infrastructure.Persistence.PinmeldDbContext>();
        return (db.Annotations.Count(a => a.OrganizationId == DemoPolicy.OrganizationId),
            db.Docs.Any(d => d.OrganizationId == DemoPolicy.OrganizationId && d.Title == "Welcome to the Pinmeld demo"),
            db.InstanceSettings.Any(s => s.Key == InstanceSetting.DemoBuilt));
    }

    [Fact]
    public async Task The_sample_docs_open_with_their_text_in_the_editor()
    {
        var (visitor, _) = await VisitorAsync();
        using var docs = await visitor.GetAsync(new Uri($"/api/orgs/{DemoPolicy.OrganizationId}/docs", UriKind.Relative));
        var tree = await docs.ReadAsync<DocTreeDto>();

        await using var probe = await DocsProbe.ConnectAsync(factory, visitor);
        foreach (var title in new[] { "Welcome to the Pinmeld demo", "Run your own Pinmeld", "Checkout bugs", "Everything a doc can do" })
        {
            var doc = Assert.Single(tree.Docs, d => d.Title == title);
            using var ydoc = new YDotNet.Document.Doc();
            var text = ydoc.Text("content");
            var open = await probe.OpenAsync(doc.Id);
            Apply(ydoc, open);
            Assert.True(Read(ydoc, text).Length > 100, $"{title} opened with: {Read(ydoc, text)}");
            // Locked: visitors read and review it, but the team's text stays as written.
            Assert.False(open.CanEdit, $"{title} can be edited");
        }

        // Every Markdown doc is locked; the board and the kanban stay open for visitors to try.
        using (var locked = await visitor.GetAsync(new Uri($"/api/orgs/{DemoPolicy.OrganizationId}/docs", UriKind.Relative)))
        {
            var guide = DemoSeeder.GuideDocs.Select(g => g.Id).ToHashSet();
            var seeded = (await locked.ReadAsync<LockedKindsTreeDto>()).Docs
                .Where(d => guide.Contains(d.Id) || d.Title is "Welcome to the Pinmeld demo" or "Run your own Pinmeld" or "Checkout bugs"
                    or "Everything a doc can do" or "Demo map" or "Demo roadmap")
                .ToList();
            Assert.Equal(6 + guide.Count, seeded.Count);
            Assert.All(seeded, d => Assert.Equal(d.Kind == "doc", d.IsLocked));
            Assert.Contains(seeded, d => d.Kind == "board");
            Assert.Contains(seeded, d => d.Kind == "kanban");
        }

        // The board: its cards and arrow, with the docs on it among them.
        var board = Assert.Single(tree.Docs, d => d.Title == "Demo map" && d.Kind == "board");
        using var boardDoc = new YDotNet.Document.Doc();
        var cards = boardDoc.Map("cards");
        var arrows = boardDoc.Map("arrows");
        Apply(boardDoc, await probe.OpenAsync(board.Id));
        using var read = boardDoc.ReadTransaction();
        Assert.Equal(8u, cards.Length(read));
        Assert.Equal(1u, arrows.Length(read));
        var welcome = Assert.Single(tree.Docs, d => d.Title == "Welcome to the Pinmeld demo");
        Assert.Contains(cards.Iterate(read), c => c.Value.Map?.Get(read, "docId")?.String == welcome.Id.ToString());
    }

    [Fact]
    public async Task The_sample_docs_and_tags_each_have_their_own_icon_and_colour()
    {
        var (visitor, _) = await VisitorAsync();
        using var docs = await visitor.GetAsync(new Uri($"/api/orgs/{DemoPolicy.OrganizationId}/docs", UriKind.Relative));
        var tree = await docs.ReadAsync<DocTreeDto>();

        var samples = tree.Docs.Where(d => d.Title is "Welcome to the Pinmeld demo" or "Run your own Pinmeld" or "Checkout bugs"
            or "Demo roadmap" or "Everything a doc can do" or "Demo map").ToList();
        Assert.Equal(6, samples.Count);
        Assert.All(samples, d => Assert.False(d.Icon is null || d.Color is null, $"{d.Title} has no icon or colour"));
        Assert.Equal(6, samples.Select(d => d.Icon).Distinct().Count());
        Assert.Equal(6, samples.Select(d => d.Color).Distinct().Count());

        var tags = tree.Tags ?? [];
        foreach (var tag in new[] { "bugs", "checkout", "showcase" })
        {
            Assert.Contains(tags, t => t.Tag == tag && t.Icon is not null && t.Color is not null);
        }
    }

    [Fact]
    public async Task Visitors_see_live_and_frozen_sample_charts_and_make_their_own()
    {
        var (visitor, _) = await VisitorAsync();
        var org = DemoPolicy.OrganizationId;
        using var list = await visitor.GetAsync(new Uri($"/api/orgs/{org}/metrics?projectId={DemoPolicy.ProductId}", UriKind.Relative));
        var metrics = await list.ReadAsync<List<MetricDto>>();
        Assert.Equal(["Checkout errors", "Orders", "Page time (p95)", "Shop traffic"], metrics.Select(m => m.Name).Order(StringComparer.Ordinal));

        // Live, with the sample shop's releases marked.
        var traffic = metrics.Single(m => m.Name == "Shop traffic");
        using (var answer = await visitor.PostJsonAsync($"/api/metrics/{traffic.Id}/query", new { range = "7d" }))
        {
            using var json = System.Text.Json.JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
            Assert.Equal(3, json.RootElement.GetProperty("columns").GetArrayLength());
            Assert.InRange(json.RootElement.GetProperty("markers").GetArrayLength(), 1, 3);
        }

        // The report's frozen chart.
        using var tree = await visitor.GetAsync(new Uri($"/api/orgs/{org}/docs", UriKind.Relative));
        var docs = (await tree.ReadAsync<DocTreeDto>()).Docs;
        Assert.Contains(docs, d => d.Title == DemoSeeder.DashboardTitle && d.Kind == "board");
        var report = Assert.Single(docs, d => d.Title == DemoSeeder.ReportTitle);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
            var snapshot = await db.MetricSnapshots.SingleAsync(s => s.OrganizationId == org);
            var text = await scope.ServiceProvider.GetRequiredService<DocText>().ReadAsync(report.Id, default);
            Assert.Contains($"![[snapshot:{snapshot.Id}]]", text, StringComparison.Ordinal);
            using var frozen = await visitor.GetAsync(new Uri($"/api/metric-snapshots/{snapshot.Id}", UriKind.Relative));
            Assert.Equal("Orders, last week", (await frozen.ReadAsync<SnapshotDto>()).Name);
        }

        using var made = await visitor.PostJsonAsync($"/api/orgs/{org}/metrics", new
        {
            projectId = DemoPolicy.ProductId, dataSourceId = traffic.DataSourceId, name = $"Mine {Guid.NewGuid():N}", query = new { series = "orders" },
        });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
    }

    [Fact]
    public async Task Visitors_look_round_the_sample_site_map_but_cannot_map_sites_or_audit_pages()
    {
        var (visitor, _) = await VisitorAsync();
        using var tree = await visitor.GetAsync(new Uri($"/api/orgs/{DemoPolicy.OrganizationId}/docs", UriKind.Relative));
        var map = Assert.Single((await tree.ReadAsync<DocTreeDto>()).Docs, d => d.Title == DemoSeeder.ShopMapTitle);

        using var read = await visitor.GetAsync(new Uri($"/api/docs/{map.Id}/sitemap", UriKind.Relative));
        var info = await read.ReadAsync<SiteMapDto>();
        Assert.False(info.CanRun);
        Assert.Equal("https://pinmeld.online/try/shop/", info.StartUrl);
        Assert.Equal(2, info.Runs.Count);
        Assert.All(info.Runs, r => Assert.Equal("done", r.Status));

        // The latest run: the real crawl of the shop, with its slugs, its broken link and its problems.
        using var latest = await visitor.GetAsync(new Uri($"/api/docs/{map.Id}/sitemap/runs/{info.Runs[0].Id}", UriKind.Relative));
        var detail = await latest.ReadAsync<SiteMapRunDetailDto>();
        Assert.Equal(23, detail.Pages.Count);
        Assert.Contains(detail.Pages, p => p.Route == "/try/shop/product/:slug");
        Assert.Contains(detail.Pages, p => p.Route == "/try/shop/account/orders/:id"); // behind the practice sign-in
        Assert.Contains(detail.Pages, p => p.Route == "/try/shop/category/:slug");
        Assert.Equal("https://pinmeld.online/try/shop/warranty/", Assert.Single(detail.Findings, f => f.Kind == "broken").Url);
        Assert.Contains(detail.Findings, f => f.Kind == "accessibility");
        Assert.Contains(detail.Pages.SelectMany(p => p.Links), l => l.Opens?.Contains("https://pinmeld.online/try/shop/product/trail-runner-2/?colour=blue") == true);
        // It signs in with the practice account's form, and its token is fixed: pinmeld.online publishes it, every reset.
        using (var server = await visitor.GetAsync(new Uri($"/api/docs/{map.Id}/sitemap/server", UriKind.Relative)))
        {
            using var settings = System.Text.Json.JsonDocument.Parse(await server.Content.ReadAsStringAsync());
            Assert.Equal($"pinmeld-site-map: {DemoSeeder.ShopVerifyToken}", settings.RootElement.GetProperty("verifyLine").GetString());
            var login = settings.RootElement.GetProperty("login");
            Assert.Equal("form", login.GetProperty("kind").GetString());
            Assert.Equal("practice@pinmeld.online", login.GetProperty("username").GetString());
            Assert.True(login.GetProperty("hasPassword").GetBoolean());
            Assert.DoesNotContain("trailhead-practice", settings.RootElement.GetRawText(), StringComparison.Ordinal);
        }

        // The earlier run, two days before: no search page yet, and a broken basket.
        using var earlier = await visitor.GetAsync(new Uri($"/api/docs/{map.Id}/sitemap/runs/{info.Runs[1].Id}", UriKind.Relative));
        var before = await earlier.ReadAsync<SiteMapRunDetailDto>();
        Assert.DoesNotContain(before.Pages, p => p.Url.EndsWith("/search/", StringComparison.Ordinal));
        Assert.Equal(500, before.Pages.Single(p => p.Url.EndsWith("/basket/", StringComparison.Ordinal)).Status);

        // Checklists on its forms, part ticked on the latest run, that visitors look at but don't change.
        using (var checks = await visitor.GetAsync(new Uri($"/api/docs/{map.Id}/sitemap/checks", UriKind.Relative)))
        {
            var list = await checks.ReadAsync<SiteMapChecksDto>();
            Assert.False(list.CanEdit);
            Assert.Equal(info.Runs[0].Id, list.RunId);
            Assert.Contains(list.Checks, c => c.Selector == "input#email" && c.Done is not null);
            Assert.Contains(list.Checks, c => c.Done is null);
            using var tick = await visitor.PutJsonAsync($"/api/docs/{map.Id}/sitemap/checks/{list.Checks[0].Id}/done", new { done = true });
            Assert.Equal(HttpStatusCode.Forbidden, tick.StatusCode);
        }

        // Mapping, the server's crawler and PageSpeed audits stay off, and so do new maps.
        foreach (var (path, body) in new (string, object)[]
        {
            ($"/api/docs/{map.Id}/sitemap/runs", new { startUrl = "https://example.com/" }),
            ($"/api/docs/{map.Id}/sitemap/server-runs", new { }),
            ($"/api/docs/{map.Id}/sitemap/audits", new { url = "https://pinmeld.online/try/shop/", strategy = "mobile" }),
        })
        {
            using var refused = await visitor.PostJsonAsync(path, body);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Contains("Mapping sites is turned off", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        await ExpectRefusedAsync(
            await visitor.PostJsonAsync($"/api/orgs/{DemoPolicy.OrganizationId}/docs", new { title = "My map", kind = "sitemap", projectId = DemoPolicy.ProductId }),
            "Mapping sites is turned off");

        // Grouping routes is open: it only changes how the map is drawn.
        using var grouped = await visitor.PutJsonAsync($"/api/docs/{map.Id}/sitemap/route-rules",
            new { rules = new[] { new { parent = "/try/shop/category", group = true }, new { parent = "/try/shop/help", group = false } } });
        Assert.Equal(HttpStatusCode.OK, grouped.StatusCode);
    }

    [Fact]
    public async Task The_feature_guide_is_there_to_read_at_fixed_addresses_with_every_link_working()
    {
        var (visitor, _) = await VisitorAsync();
        foreach (var (file, id, _, _) in DemoSeeder.GuideDocs)
        {
            var (title, _) = DemoSeeder.GuideText(file);
            using var response = await visitor.GetAsync(new Uri($"/api/docs/{id}", UriKind.Relative));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var doc = await response.ReadAsync<DocDto>();
            Assert.Equal(title, doc.Title);
            // Read-only for visitors, so it stays as written.
            Assert.False(doc.CanEdit, $"{title} can be edited");
            Assert.All(doc.Links, l => Assert.True(l.DocId is not null, $"{title} links to [[{l.Text}]], which isn't a doc"));
            Assert.NotEmpty(doc.Links);
        }

        // On GitHub the files link with Markdown ([[links]] would show as brackets there), outside code anyway.
        foreach (var (file, _, _, _) in DemoSeeder.GuideDocs)
        {
            var (_, raw) = DemoSeeder.GuideText(file);
            var prose = System.Text.RegularExpressions.Regex.Replace(raw, @"```.*?```|`[^`\n]*`", "", System.Text.RegularExpressions.RegexOptions.Singleline);
            Assert.DoesNotContain("[[", prose, StringComparison.Ordinal);
        }

        // The sample docs the guide links to are at the addresses its files use.
        using var tree = await visitor.GetAsync(new Uri($"/api/orgs/{DemoPolicy.OrganizationId}/docs", UriKind.Relative));
        var docs = (await tree.ReadAsync<DocTreeDto>()).Docs;
        foreach (var (title, id) in DemoSeeder.SampleDocIds)
        {
            Assert.Contains(docs, d => d.Id == id && d.Title == title);
        }

        // Every picture the guide shows is served, to anyone (like the guide's text on GitHub).
        using var anonymous = factory.CreateClient();
        var pictures = DemoSeeder.GuideDocs.SelectMany(g => System.Text.RegularExpressions.Regex.Matches(DemoSeeder.GuideText(g.File).Text, @"\(/api/demo/guide/([^)]+)\)"))
            .Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.NotEmpty(pictures);
        foreach (var picture in pictures)
        {
            using var served = await anonymous.GetAsync(new Uri($"/api/demo/guide/{picture}", UriKind.Relative));
            Assert.True(served.StatusCode == HttpStatusCode.OK, $"{picture}: {served.StatusCode}");
            Assert.Equal("image/webp", served.Content.Headers.ContentType?.MediaType);
        }

        using var missing = await anonymous.GetAsync(new Uri("/api/demo/guide/..%2Fprofanity-en.json", UriKind.Relative));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        var admin = await factory.SignInAsAdminAsync();
        await admin.PostJsonAsync("/api/admin/demo/reset", new { }).ExpectAsync(HttpStatusCode.NoContent);
        using var again = await visitor.GetAsync(new Uri($"/api/docs/{DemoSeeder.GuideDocs[0].Id}", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }

    [Fact]
    public async Task Visitors_appear_to_each_other_as_guests()
    {
        var (visitor, me) = await VisitorAsync();
        var (_, other) = await VisitorAsync();

        Assert.Equal(DemoPolicy.GuestName(me.Id), me.DisplayName);
        Assert.StartsWith("Guest ", me.DisplayName, StringComparison.Ordinal);
        Assert.DoesNotContain("Test User", me.DisplayName, StringComparison.Ordinal);
        await ExpectRefusedAsync(await visitor.PatchJsonAsync("/api/me", new { preferredName = "Bob" }), "guest");

        using var members = await visitor.GetAsync(new Uri($"/api/orgs/{DemoPolicy.OrganizationId}/members", UriKind.Relative));
        var list = await members.ReadAsync<List<JsonElement>>();
        var them = Assert.Single(list, m => m.GetProperty("userId").GetGuid() == other.Id);
        Assert.Equal(DemoPolicy.GuestName(other.Id), them.GetProperty("displayName").GetString());
        Assert.All(list, m => Assert.Equal("", m.GetProperty("email").GetString()));
        Assert.DoesNotContain(other.Email, await members.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var team = await visitor.GetAsync(new Uri($"/api/teams/{DemoPolicy.VisitorsTeamId}/members", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, team.StatusCode);
        Assert.DoesNotContain(other.Email, await team.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using var people = await visitor.GetAsync(new Uri($"/api/access/project/{DemoPolicy.ProductId}/people", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, people.StatusCode);
        Assert.DoesNotContain(other.Email, await people.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // Administrators still see who's who, to moderate.
        var admin = await factory.SignInAsAdminAsync();
        using var adminView = await admin.GetAsync(new Uri($"/api/orgs/{DemoPolicy.OrganizationId}/members", UriKind.Relative));
        Assert.Contains(other.Email, await adminView.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Everyone_together_gets_so_many_comments_a_day()
    {
        var (visitor, _) = await VisitorAsync();
        var options = factory.Services.GetRequiredService<DemoPolicy>().Options;
        var before = options.TotalCommentsPerDay;
        try
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<Pinmeld.Infrastructure.Persistence.PinmeldDbContext>();
                var since = factory.Services.GetRequiredService<DemoPolicy>().DayStart();
                options.TotalCommentsPerDay = db.Annotations.Count(a => a.OrganizationId == DemoPolicy.OrganizationId && a.CreatedAt >= since) + 1;
            }

            using var last = await CommentAsync(visitor, Practice, "The last one today");
            Assert.Equal(HttpStatusCode.Created, last.StatusCode);
            var (someoneElse, _) = await VisitorAsync();
            await ExpectRefusedAsync(await CommentAsync(someoneElse, Practice, "One too many"), "all the new comments");
        }
        finally
        {
            options.TotalCommentsPerDay = before;
        }
    }

    [Fact]
    public async Task The_reset_forgets_visitors_who_have_gone_and_old_audit_entries()
    {
        var (_, gone) = await VisitorAsync();
        var (_, still) = await VisitorAsync();
        var oldEvent = Guid.CreateVersion7();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Pinmeld.Infrastructure.Persistence.PinmeldDbContext>();
            var user = db.Users.Single(u => u.Id == gone.Id);
            user.LastSignInAt = DateTime.UtcNow.AddDays(-40);
            var stillHere = db.Users.Single(u => u.Id == still.Id);
            stillHere.PreferredName = "Real Name"; // from before the server was a demo
            stillHere.AvatarUrl = "https://example.com/me.png";
            db.AuditEvents.Add(new Pinmeld.Domain.Auditing.AuditEvent { Id = oldEvent, Action = "test.old", OccurredAt = DateTime.UtcNow.AddDays(-60) });
            await db.SaveChangesAsync();
        }

        var admin = await factory.SignInAsAdminAsync();
        await admin.PostJsonAsync("/api/admin/demo/reset", new { }).ExpectAsync(HttpStatusCode.NoContent);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Pinmeld.Infrastructure.Persistence.PinmeldDbContext>();
            Assert.False(db.Users.Any(u => u.Id == gone.Id));
            var stillHere = db.Users.Single(u => u.Id == still.Id);
            Assert.Null(stillHere.PreferredName);
            Assert.Null(stillHere.AvatarUrl);
            Assert.Equal(DemoPolicy.GuestName(still.Id), stillHere.DisplayName);
            Assert.False(db.AuditEvents.Any(a => a.Id == oldEvent));
            Assert.True(db.OrganizationMembers.Any(m => m.UserId == still.Id && m.OrganizationId == DemoPolicy.OrganizationId));
        }
    }

    private async Task<(HttpClient Client, MeDto Me)> VisitorAsync()
    {
        await DemoReadyAsync();
        var client = await factory.SignInAsync(Identities.Consumer());
        using var me = await client.GetAsync(new Uri("/api/me", UriKind.Relative));
        return (client, await me.ReadAsync<MeDto>());
    }

    /// <summary>The demo organisation is built in the background when the server starts; wait for it.</summary>
    private async Task DemoReadyAsync()
    {
        for (var i = 0; i < 100; i++)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<Pinmeld.Infrastructure.Persistence.PinmeldDbContext>();
            if (db.InstanceSettings.Any(s => s.Key == InstanceSetting.DemoBuilt))
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("The demo organisation wasn't built.");
    }

    private static Task<HttpResponseMessage> CommentAsync(HttpClient client, string url, string body, string kind = "Pin") =>
        client.PostJsonAsync($"/api/projects/{DemoPolicy.ProductId}/live/annotations", new
        {
            url, kind, body,
            anchor = new { element = new { path = new[] { "h1" }, tag = "h1" } },
            geometry = kind == "Ink" ? (object)new { kind, points = new[] { new[] { 0.1, 0.1, 0.5 } }, size = 4 } : new { kind = "Pin", point = new { x = 0.5, y = 0.5 } },
            viewportWidth = 1200,
        });

    private static async Task ExpectRefusedAsync(HttpResponseMessage response, string reason)
    {
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{response.StatusCode}: {body}");
            Assert.Contains(reason, body, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static byte[] Insert(YDotNet.Document.Doc ydoc, YDotNet.Document.Types.Texts.Text text, string value)
    {
        byte[] before;
        using (var read = ydoc.ReadTransaction())
        {
            before = read.StateVectorV1();
        }

        using (var write = ydoc.WriteTransaction())
        {
            text.Insert(write, text.Length(write), value);
        }

        using var after = ydoc.ReadTransaction();
        return after.StateDiffV1(before);
    }

    private static void Apply(YDotNet.Document.Doc ydoc, DocOpenDto opened)
    {
        using var write = ydoc.WriteTransaction();
        if (opened.State is { Length: > 0 } state)
        {
            write.ApplyV1(state);
        }

        foreach (var update in opened.Updates)
        {
            write.ApplyV1(update.Bytes);
        }
    }

    private static string Read(YDotNet.Document.Doc ydoc, YDotNet.Document.Types.Texts.Text text)
    {
        using var read = ydoc.ReadTransaction();
        return text.String(read);
    }
}
