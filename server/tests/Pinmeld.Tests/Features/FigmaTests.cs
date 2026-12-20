using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using Microsoft.Extensions.DependencyInjection;
using Pinmeld.Api.Features.Sites;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record FigmaFrameDto(Guid Id, string NodeId, string Name, double Width, double Height, List<string> PagePatterns, string ImageUrl, string FigmaUrl);

public sealed record FigmaFileDto(Guid Id, string FileKey, string Name, string Url, Guid? FeatureId, string? Version, string? LastError, List<FigmaFrameDto> Frames);

public sealed record FigmaAvailableDto(string NodeId, string Name, string Page, double Width, double Height, bool Chosen);

public sealed record FigmaLinkedDto(FigmaFileDto File, List<FigmaAvailableDto> Available);

public sealed record FigmaDesignDto(Guid FileId, string FileName, FigmaFrameDto Frame);

public sealed record CommentDesignDto(Guid? FrameId, string FileKey, string NodeId, string FrameName, string? Version, double X, double Y, string FigmaUrl);

public sealed record DesignedCommentDto(Guid Id, CommentDesignDto? Design);

public sealed record DesignedPageDto(List<DesignedCommentDto> Annotations);

public sealed record FigmaScreenDto(string Path, string NodeId, string Name, double Width, double Height);

public sealed record FigmaSiteSourceDto(string FileKey, string FileName, string? StartNodeId, string? Version, List<FigmaScreenDto> Screens);

public sealed record FigmaSiteDto(int? LiveVersion, FigmaSiteSourceDto? Figma);

public sealed record FigmaSyncDto(bool SyncComments, bool Webhook, bool CanSync, string? SyncError);

public sealed record SyncedReplyDto(Guid Id, string Body, AuthorDto Author, int Version);

public sealed record SyncedCommentDto(Guid Id, string Body, string Status, string Via, AuthorDto Author, int Version, JsonElement Geometry, List<SyncedReplyDto> Replies);

public sealed record SyncedPageDto(string PageUrl, List<SyncedCommentDto> Annotations);

public sealed record FigmaConnectionDto(bool AppAvailable, bool Exists, bool HasToken, string? TokenLogin, bool AllProjects, List<Guid> ProjectIds);

/// <summary>Figma: connecting accounts, linking files, rendering frames once per file version, and who can see them.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class FigmaTests(PinmeldApiFactory factory)
{
    private const string Api = "https://api.figma.com";
    private const string ImageHost = "https://figma-images.test";

    /// <summary>Not a real PNG, but enough to tell renders apart.</summary>
    private static byte[] Png(string text) => [0x89, (byte)'P', (byte)'N', (byte)'G', .. Encoding.UTF8.GetBytes(text)];

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    /// <summary>
    /// A fake Figma file with two frames on one page. <paramref name="version"/> is read each time, so a test can change the
    /// file. Each render answers with an address naming the version and node.
    /// </summary>
    private void InstallFile(string key, Func<string> version)
    {
        factory.Outbound.Responders[$"{Api}/v1/files/{key}"] = (_, _) => Json(new
        {
            name = "Checkout", version = version(), lastModified = "2026-12-01T10:00:00Z",
            document = new
            {
                children = new object[]
                {
                    new
                    {
                        name = "Web", type = "CANVAS",
                        children = new object[]
                        {
                            new { id = "1:2", name = "Cart", type = "FRAME", absoluteBoundingBox = new { width = 1440.0, height = 900.0 } },
                            new { id = "1:3", name = "Pay", type = "FRAME", absoluteBoundingBox = new { width = 1440.0, height = 1200.0 } },
                            new { id = "1:4", name = "a note", type = "TEXT" },
                        },
                    },
                },
            },
        });
        factory.Outbound.Responders[$"{Api}/v1/files/{key}/meta"] = (_, _) => Json(new { file = new { name = "Checkout", version = version() } });
        factory.Outbound.Responders[$"{Api}/v1/images/{key}"] = (request, _) =>
        {
            var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
            var ids = query["ids"]!.Split(',');
            return Json(new { err = (string?)null, images = ids.ToDictionary(id => id, id => $"{ImageHost}/{key}/{query["version"]}/{id.Replace(':', '-')}.png") });
        };
        factory.Outbound.Responders[$"{ImageHost}/{key}/"] = (request, _) =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Png(request.RequestUri!.AbsolutePath)) };
    }

    /// <summary>Personal access tokens starting <c>figd_</c> are accepted, and belong to the handle after it.</summary>
    private void InstallMe() =>
        factory.Outbound.Responders[$"{Api}/v1/me"] = (request, _) =>
            request.Headers.TryGetValues("X-Figma-Token", out var tokens) && tokens.Single() is var token && token.StartsWith("figd_", StringComparison.Ordinal)
                ? Json(new { id = "u-" + token, handle = token[5..] })
                : request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } bearer } && bearer.StartsWith("fgo_", StringComparison.Ordinal)
                    ? Json(new { id = "u-" + bearer, handle = bearer[4..] })
                    : new HttpResponseMessage(HttpStatusCode.Forbidden);

    private static string Key() => $"F{Guid.NewGuid():N}"[..22];

    [Fact]
    public async Task People_connect_their_Figma_accounts_with_basic_client_auth_and_tokens_are_refreshed_at_figmas_own_address()
    {
        InstallMe();
        var refreshes = 0;
        factory.Outbound.Responders[$"{Api}/v1/oauth/token"] = (request, body) =>
        {
            var form = HttpUtility.ParseQueryString(body);
            var basic = Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization!.Parameter!));
            return request.Headers.Authorization.Scheme == "Basic" && basic == "fg-client:fg-secret" && form["client_secret"] is null
                && form["grant_type"] == "authorization_code" && form["code_verifier"] is { Length: > 40 } && form["code"] is { } code
                ? Json(new { access_token = $"fgo_{code[5..]}", token_type = "bearer", expires_in = 60, refresh_token = "fgr_1" })
                : Json(new { error = "invalid_client" }, HttpStatusCode.BadRequest);
        };
        factory.Outbound.Responders[$"{Api}/v1/oauth/refresh"] = (request, body) =>
        {
            refreshes++;
            var form = HttpUtility.ParseQueryString(body);
            return request.Headers.Authorization!.Scheme == "Basic" && form["refresh_token"] == "fgr_1" && form["grant_type"] is null
                ? Json(new { access_token = "fgo_ana", token_type = "bearer", expires_in = 7_776_000 })
                : Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
        };

        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var projectId = (await Scenario.CreateProjectAsync(admin, org.Id)).Id;
        using var _ = admin;

        using var start = await admin.GetAsync(new Uri("/api/me/tracker-accounts/figma/connect?returnTo=/settings", UriKind.Relative));
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        var authorize = start.Headers.Location!;
        Assert.StartsWith("https://www.figma.com/oauth?", authorize.ToString(), StringComparison.Ordinal);
        var query = HttpUtility.ParseQueryString(authorize.Query);
        Assert.Equal(("fg-client", "S256", "code"), (query["client_id"], query["code_challenge_method"], query["response_type"]));
        Assert.Contains("file_comments:write", query["scope"], StringComparison.Ordinal);
        Assert.DoesNotContain("files:read", query["scope"], StringComparison.Ordinal);

        using (var back = await admin.GetAsync(new Uri($"/api/me/tracker-accounts/figma/callback?code=code-ana&state={Uri.EscapeDataString(query["state"]!)}", UriKind.Relative)))
        {
            Assert.Equal("/settings", back.Headers.Location!.ToString());
        }

        using (var accounts = await admin.GetAsync(new Uri("/api/me/tracker-accounts", UriKind.Relative)))
        {
            var figma = Assert.Single(await accounts.ReadAsync<List<TrackerAccountDto>>(), a => a.Kind == "figma");
            Assert.Equal(("Figma", "ana"), (figma.Name, figma.Login));
        }

        // Figma isn't somewhere issues are made.
        await admin.GetAsync(new Uri("/api/me/tracker-accounts/figma/places", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);

        // The token expires within two minutes, so linking a file (which reads it with the admin's own account) refreshes it first,
        // keeping the refresh token Figma doesn't send again.
        var key = Key();
        InstallFile(key, () => "100");
        using (var linked = await admin.PostJsonAsync($"/api/projects/{projectId}/figma/files", new { url = $"https://www.figma.com/design/{key}/Checkout" }))
        {
            Assert.Equal(HttpStatusCode.Created, linked.StatusCode);
        }

        Assert.Equal(1, refreshes);
        Assert.Equal("Bearer fgo_ana", factory.Outbound.To($"{Api}/v1/files/{key}").Last().Request.Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task Frames_are_rendered_once_per_file_version_and_shown_only_to_people_who_can_see_the_project()
    {
        InstallMe();
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var projectId = (await Scenario.CreateProjectAsync(admin, org.Id)).Id;
        var (viewer, _) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Viewer");
        var otherOrg = await Scenario.CreateOrganizationAsync(admin);
        var (outsider, _) = await Scenario.AddMemberAsync(factory, admin, otherOrg.Id, "Admin");
        using var _a = admin;
        using var _v = viewer;
        using var _o = outsider;

        // Without an account to read files with, linking says so.
        var key = Key();
        var version = "200";
        InstallFile(key, () => version);
        await admin.PostJsonAsync($"/api/projects/{projectId}/figma/files", new { url = $"https://www.figma.com/design/{key}/Checkout" }).ExpectAsync(HttpStatusCode.Conflict);

        // The organisation's shared token is checked with Figma before it's saved.
        await admin.PutJsonAsync($"/api/orgs/{org.Id}/figma", new { token = "nope" }).ExpectAsync(HttpStatusCode.BadRequest);
        using (var saved = await admin.PutJsonAsync($"/api/orgs/{org.Id}/figma", new { token = "figd_renders" }))
        {
            var connection = await saved.ReadAsync<FigmaConnectionDto>();
            Assert.Equal((true, true, "renders", true), (connection.AppAvailable, connection.HasToken, connection.TokenLogin, connection.AllProjects));
        }

        await viewer.GetAsync(new Uri($"/api/orgs/{org.Id}/figma", UriKind.Relative)).ExpectAsync(HttpStatusCode.Forbidden);
        await viewer.PostJsonAsync($"/api/projects/{projectId}/figma/files", new { url = key }).ExpectAsync(HttpStatusCode.Forbidden);
        await admin.PostJsonAsync($"/api/projects/{projectId}/figma/files", new { url = "https://example.com/design/x" }).ExpectAsync(HttpStatusCode.BadRequest);

        // A frame's address links the file and chooses that frame; only frames at the top of a page are offered.
        using var linked = await admin.PostJsonAsync($"/api/projects/{projectId}/figma/files", new { url = $"https://www.figma.com/design/{key}/Checkout?node-id=1-2&t=abc" });
        var link = await linked.ReadAsync<FigmaLinkedDto>(HttpStatusCode.Created);
        Assert.Equal(("Checkout", "200"), (link.File.Name, link.File.Version));
        Assert.Equal(["1:2", "1:3"], link.Available.Select(a => a.NodeId));
        var cart = Assert.Single(link.File.Frames);
        Assert.Equal(("1:2", "Cart", 1440.0), (cart.NodeId, cart.Name, cart.Width));
        Assert.Equal($"https://www.figma.com/design/{key}?node-id=1-2", cart.FigmaUrl);
        Assert.Equal("figd_renders", factory.Outbound.To($"{Api}/v1/files/{key}").Last().Request.Headers.GetValues("X-Figma-Token").Single());

        // Both frames, Pay first, Pay a design for the pay page.
        using (var updated = await admin.PutJsonAsync($"/api/projects/{projectId}/figma/files/{link.File.Id}",
            new { frames = new object[] { new { nodeId = "1:3", pagePatterns = new[] { "shop.test/pay*" } }, new { nodeId = "1:2" } } }))
        {
            Assert.Equal(["Pay", "Cart"], (await updated.ReadAsync<FigmaFileDto>()).Frames.Select(f => f.Name));
        }

        await admin.PutJsonAsync($"/api/projects/{projectId}/figma/files/{link.File.Id}", new { frames = new[] { new { nodeId = "9:9" } } })
            .ExpectAsync(HttpStatusCode.BadRequest);

        // Seeing a frame renders the file's frames in one request, once; the viewer sees the same picture without asking Figma again.
        var renders = factory.Outbound.To($"{Api}/v1/images/{key}").Count();
        var first = await ImageAsync(admin, cart.ImageUrl);
        Assert.Equal($"/{key}/200/1-2.png", first);
        Assert.Equal(first, await ImageAsync(viewer, cart.ImageUrl));
        Assert.Equal(renders + 1, factory.Outbound.To($"{Api}/v1/images/{key}").Count());
        var request = HttpUtility.ParseQueryString(factory.Outbound.To($"{Api}/v1/images/{key}").Last().Request.RequestUri!.Query);
        Assert.Equal(("png", "2", "200"), (request["format"], request["scale"], request["version"]));
        Assert.Equal(["1:3", "1:2"], request["ids"]!.Split(','));

        // People outside the organisation can't see it.
        await outsider.GetAsync(new Uri(cart.ImageUrl, UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        await outsider.GetAsync(new Uri($"/api/projects/{projectId}/figma/files", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);

        // The file changes in Figma: a check notices, and the next look renders again at the new version.
        version = "201";
        using (var checkedFile = await viewer.PostAsync(new Uri($"/api/projects/{projectId}/figma/files/{link.File.Id}/check", UriKind.Relative), null))
        {
            Assert.Equal(HttpStatusCode.Forbidden, checkedFile.StatusCode); // Viewers can't ask Figma
        }

        await admin.PostAsync(new Uri($"/api/projects/{projectId}/figma/files/{link.File.Id}/check", UriKind.Relative), null).ExpectAsync(HttpStatusCode.OK);
        Assert.Equal($"/{key}/201/1-2.png", await ImageAsync(viewer, cart.ImageUrl));

        // The pay page's design is Pay; other pages have none.
        using (var designs = await viewer.GetAsync(new Uri($"/api/projects/{projectId}/figma/designs?url={Uri.EscapeDataString("https://shop.test/pay?step=2")}", UriKind.Relative)))
        {
            Assert.Equal(["Pay"], (await designs.ReadAsync<List<FigmaDesignDto>>()).Select(d => d.Frame.Name));
        }

        using (var none = await viewer.GetAsync(new Uri($"/api/projects/{projectId}/figma/designs?url={Uri.EscapeDataString("https://shop.test/cart")}", UriKind.Relative)))
        {
            Assert.Empty(await none.ReadAsync<List<FigmaDesignDto>>());
        }

        // Docs and boards in the organisation find the frame (![[figma:…]]) through the products their readers can see.
        var frameUrl = $"/api/orgs/{org.Id}/figma/frame?file={key}&node=1:3";
        using (var found = await viewer.GetAsync(new Uri(frameUrl, UriKind.Relative)))
        {
            var design = await found.ReadAsync<FigmaDesignDto>();
            Assert.Equal(("Checkout", "Pay", link.File.Id), (design.FileName, design.Frame.Name, design.FileId));
        }

        // A frame nobody chose, and people outside the organisation, get nothing.
        await viewer.GetAsync(new Uri($"/api/orgs/{org.Id}/figma/frame?file={key}&node=1:4", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        await outsider.GetAsync(new Uri(frameUrl, UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);

        // Unlinking takes the pictures with it.
        await admin.DeleteAsync(new Uri($"/api/projects/{projectId}/figma/files/{link.File.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NoContent);
        await admin.GetAsync(new Uri(cart.ImageUrl, UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_file_linked_to_a_restricted_feature_is_shown_only_to_people_who_can_see_the_feature()
    {
        InstallMe();
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var projectId = (await Scenario.CreateProjectAsync(admin, org.Id)).Id;
        var (viewer, _) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Viewer");
        using var _a = admin;
        using var _v = viewer;
        await admin.PutJsonAsync($"/api/orgs/{org.Id}/figma", new { token = "figd_renders" }).ExpectAsync(HttpStatusCode.OK);
        using var created = await admin.PostJsonAsync($"/api/projects/{projectId}/features", new { name = "Admin", urlPatterns = new[] { "shop.test/admin*" }, isRestricted = true });
        var featureId = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();

        var key = Key();
        InstallFile(key, () => "300");
        using var linked = await admin.PostJsonAsync($"/api/projects/{projectId}/figma/files", new { url = $"https://www.figma.com/design/{key}/x?node-id=1-2", featureId });
        var link = await linked.ReadAsync<FigmaLinkedDto>(HttpStatusCode.Created);
        var frame = Assert.Single(link.File.Frames);

        // The admin sees it; the product's Viewer, without the restricted feature, doesn't, by any route.
        await admin.GetAsync(new Uri($"/api/orgs/{org.Id}/figma/frame?file={key}&node=1:2", UriKind.Relative)).ExpectAsync(HttpStatusCode.OK);
        await viewer.GetAsync(new Uri($"/api/orgs/{org.Id}/figma/frame?file={key}&node=1:2", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        await viewer.GetAsync(new Uri(frame.ImageUrl, UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        using (var files = await viewer.GetAsync(new Uri($"/api/projects/{projectId}/figma/files", UriKind.Relative)))
        {
            Assert.Empty(await files.ReadAsync<List<FigmaFileDto>>());
        }

        using (var designs = await viewer.GetAsync(new Uri($"/api/projects/{projectId}/figma/designs?url={Uri.EscapeDataString("https://shop.test/admin/users")}", UriKind.Relative)))
        {
            Assert.Empty(await designs.ReadAsync<List<FigmaDesignDto>>());
        }
    }

    [Fact]
    public async Task An_account_with_a_view_seat_hitting_figmas_monthly_limit_is_told_what_seat_renders_need()
    {
        InstallMe();
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var projectId = (await Scenario.CreateProjectAsync(admin, org.Id)).Id;
        using var _ = admin;
        await admin.PutJsonAsync($"/api/orgs/{org.Id}/figma", new { token = "figd_viewer" }).ExpectAsync(HttpStatusCode.OK);

        var key = Key();
        factory.Outbound.Responders[$"{Api}/v1/files/{key}"] = (_, _) =>
        {
            var limited = Json(new { status = 429, err = "Rate limit exceeded" }, HttpStatusCode.TooManyRequests);
            limited.Headers.Add("X-Figma-Rate-Limit-Type", "low");
            limited.Headers.Add("Retry-After", "86400");
            return limited;
        };

        using var response = await admin.PostJsonAsync($"/api/projects/{projectId}/figma/files", new { url = key });
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("figma-low-seat", problem.GetProperty("type").GetString());
        Assert.Contains("Full or Dev seat", problem.GetProperty("title").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Figma_addresses_are_off_while_the_feature_is_off()
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        using var _ = admin;
        await admin.PutJsonAsync("/api/admin/features", new { figma = false }).ExpectAsync(HttpStatusCode.OK);
        try
        {
            await admin.GetAsync(new Uri($"/api/orgs/{org.Id}/figma", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
            using var accounts = await admin.GetAsync(new Uri("/api/me/tracker-accounts", UriKind.Relative));
            Assert.DoesNotContain(await accounts.ReadAsync<List<TrackerAccountDto>>(), a => a.Kind == "figma");
        }
        finally
        {
            await admin.PutJsonAsync("/api/admin/features", new { figma = true }).ExpectAsync(HttpStatusCode.OK);
        }
    }

    [Theory]
    [InlineData("https://www.figma.com/design/AbCdEf1234567890xyz/Checkout?node-id=1-2", "AbCdEf1234567890xyz")]
    [InlineData("https://figma.com/file/AbCdEf1234567890xyz", "AbCdEf1234567890xyz")]
    [InlineData("https://www.figma.com/proto/AbCdEf1234567890xyz/Flow", "AbCdEf1234567890xyz")]
    [InlineData("AbCdEf1234567890xyz", "AbCdEf1234567890xyz")]
    [InlineData("http://www.figma.com/design/AbCdEf1234567890xyz", null)]
    [InlineData("https://figma.com.evil.test/design/AbCdEf1234567890xyz", null)]
    [InlineData("https://www.figma.com/community/file/123", null)]
    public void File_keys_come_only_from_figma_addresses(string text, string? key) =>
        Assert.Equal(key, Pinmeld.Api.Features.Figma.FigmaClient.FileKey(text));

    [Fact]
    public async Task A_comment_made_over_a_design_says_which_frame_and_where_and_keeps_it_once_the_frame_is_unlinked()
    {
        InstallMe();
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var projectId = (await Scenario.CreateProjectAsync(admin, org.Id)).Id;
        var otherProjectId = (await Scenario.CreateProjectAsync(admin, org.Id)).Id;
        var (commenter, _) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Commenter");
        using var _a = admin;
        using var _c = commenter;
        await admin.PutJsonAsync($"/api/orgs/{org.Id}/figma", new { token = "figd_renders" }).ExpectAsync(HttpStatusCode.OK);

        var key = Key();
        InstallFile(key, () => "300");
        using var linked = await admin.PostJsonAsync($"/api/projects/{projectId}/figma/files", new { url = $"https://www.figma.com/design/{key}/Checkout?node-id=1-2" });
        var cart = Assert.Single((await linked.ReadAsync<FigmaLinkedDto>(HttpStatusCode.Created)).File.Frames);
        var otherKey = Key();
        InstallFile(otherKey, () => "1");
        using var otherLinked = await admin.PostJsonAsync($"/api/projects/{otherProjectId}/figma/files", new { url = $"https://www.figma.com/design/{otherKey}/X?node-id=1-2" });
        var elsewhere = Assert.Single((await otherLinked.ReadAsync<FigmaLinkedDto>(HttpStatusCode.Created)).File.Frames);

        var url = $"https://shop-{Guid.NewGuid():N}.test/cart";
        using var created = await commenter.PostJsonAsync($"/api/projects/{projectId}/live/annotations", new
        {
            url, kind = "Pin", body = "The button is lower than designed", viewportWidth = 1440,
            anchor = new { element = new { path = new[] { "main > button" }, tag = "button" } },
            geometry = new { kind = "Pin", point = new { x = 0.5, y = 0.5 } },
        });
        var comment = await created.ReadAsync<DesignedCommentDto>(HttpStatusCode.Created);
        Assert.Null(comment.Design);

        // Only the author says, only with a frame of the comment's own product, and only once.
        await admin.PutJsonAsync($"/api/annotations/{comment.Id}/design", new { frameId = cart.Id, x = 10, y = 20 }).ExpectAsync(HttpStatusCode.Forbidden);
        await commenter.PutJsonAsync($"/api/annotations/{comment.Id}/design", new { frameId = elsewhere.Id, x = 10, y = 20 }).ExpectAsync(HttpStatusCode.BadRequest);
        using (var set = await commenter.PutJsonAsync($"/api/annotations/{comment.Id}/design", new { frameId = cart.Id, x = 612.345, y = 803.2 }))
        {
            var design = await set.ReadAsync<CommentDesignDto>();
            Assert.Equal((cart.Id, key, "1:2", "Cart", "300", 612.3, 803.2), (design.FrameId, design.FileKey, design.NodeId, design.FrameName, design.Version, design.X, design.Y));
        }

        await commenter.PutJsonAsync($"/api/annotations/{comment.Id}/design", new { frameId = cart.Id, x = 1, y = 1 }).ExpectAsync(HttpStatusCode.Conflict);

        // The page's comments say so; unlinking the file keeps what the frame was.
        async Task<CommentDesignDto?> DesignAsync()
        {
            using var page = await admin.GetAsync(new Uri($"/api/live/annotations?url={Uri.EscapeDataString(url)}", UriKind.Relative));
            return (await page.ReadAsync<List<DesignedPageDto>>()).SelectMany(p => p.Annotations).Single(a => a.Id == comment.Id).Design;
        }

        Assert.Equal(("Cart", (Guid?)cart.Id), ((await DesignAsync())!.FrameName, (await DesignAsync())!.FrameId));
        var fileId = (await (await admin.GetAsync(new Uri($"/api/projects/{projectId}/figma/files", UriKind.Relative))).ReadAsync<List<FigmaFileDto>>()).Single().Id;
        await admin.DeleteAsync(new Uri($"/api/projects/{projectId}/figma/files/{fileId}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NoContent);
        var kept = await DesignAsync();
        Assert.Equal(("Cart", (Guid?)null, $"https://www.figma.com/design/{key}?node-id=1-2"), (kept!.FrameName, kept.FrameId, kept.FigmaUrl));
    }

    [Fact]
    public async Task A_prototype_becomes_a_site_of_script_free_pages_with_its_links_and_is_built_again_from_the_file()
    {
        InstallMe();
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (viewer, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        using var _a = admin;
        using var _v = viewer;
        await admin.PutJsonAsync($"/api/orgs/{org.Id}/figma", new { token = "figd_renders" }).ExpectAsync(HttpStatusCode.OK);
        using var created = await admin.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = $"Proto {Guid.NewGuid():N}", kind = "site" });
        var siteId = (await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id;

        var key = Key();
        var version = "500";
        InstallPrototype(key, () => version);

        await viewer.PostJsonAsync($"/api/figma/sites/{siteId}", new { url = $"https://www.figma.com/proto/{key}/Shop" }).ExpectAsync(HttpStatusCode.Forbidden);
        await admin.PostJsonAsync($"/api/figma/sites/{siteId}", new { url = "https://example.com/proto/x" }).ExpectAsync(HttpStatusCode.BadRequest);
        await admin.PostJsonAsync($"/api/figma/sites/{siteId}", new { }).ExpectAsync(HttpStatusCode.BadRequest); // nothing to build again yet

        var reads = factory.Outbound.To($"{Api}/v1/files/{key}").Count() + factory.Outbound.To($"{Api}/v1/images/{key}").Count();
        using (var built = await admin.PostJsonAsync($"/api/figma/sites/{siteId}", new { url = $"https://www.figma.com/proto/{key}/Shop?node-id=0-2" }))
        {
            var upload = await built.ReadAsync<SiteUploadDto>(HttpStatusCode.Created);
            Assert.Equal((1, "clean"), (upload.Version!.Number, upload.Version.ScanStatus));
        }

        // Three questions to Figma: the pages, the frames' contents, their pictures.
        Assert.Equal(reads + 3, factory.Outbound.To($"{Api}/v1/files/{key}").Count() + factory.Outbound.To($"{Api}/v1/images/{key}").Count());

        // The prototype's starting point is index.html; the other frames are named by node id. The notes page isn't in it.
        var site = await (await viewer.GetAsync(new Uri($"/api/docs/{siteId}/site", UriKind.Relative))).ReadAsync<FigmaSiteDto>();
        Assert.Equal((1, key, "500"), (site.LiveVersion, site.Figma!.FileKey, site.Figma.Version));
        Assert.Equal(["index.html:2:1", "2-2.html:2:2", "2-3.html:2:3"], site.Figma.Screens.Select(s => $"{s.Path}:{s.NodeId}"));

        var home = await SiteFileAsync(siteId, 1, "index.html");
        Assert.Contains("<img src=\"figma/2-1.png\" alt=\"Home\" width=\"400\" height=\"800\">", home);
        Assert.Contains("<a class=\"hot\" href=\"2-2.html\" style=\"left:20px;top:100px;width:120px;height:40px\" aria-label=\"Shop now\"", home);
        Assert.Contains("href=\"https://example.com/docs\" target=\"_blank\" rel=\"noopener noreferrer\"", home);
        Assert.Contains(">Shop now</p>", home);
        Assert.DoesNotContain("javascript:", home);
        Assert.DoesNotContain("2-3.html", home); // the hidden layer's link

        // Back goes to the one page that leads here; the old-style link still works.
        var product = await SiteFileAsync(siteId, 1, "2-2.html");
        Assert.Contains("href=\"./\" style=\"left:10px;top:10px;width:24px;height:24px\" aria-label=\"Back\"", product);
        Assert.Contains("href=\"2-3.html\"", product);

        // Text from Figma is only ever text, and no page has any script.
        var about = await SiteFileAsync(siteId, 1, "2-3.html");
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt; &amp; more", about);
        foreach (var page in new[] { home, product, about })
        {
            Assert.DoesNotContain("<script", page, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(Png($"/{key}/500/2-1.png"), await SiteBytesAsync(siteId, 1, "figma/2-1.png"));

        // Built again from the same file and frame, at the file's new version.
        version = "501";
        using (var again = await admin.PostJsonAsync($"/api/figma/sites/{siteId}", new { }))
        {
            Assert.Equal(2, (await again.ReadAsync<SiteUploadDto>(HttpStatusCode.Created)).Version!.Number);
        }

        Assert.Equal(Png($"/{key}/501/2-1.png"), await SiteBytesAsync(siteId, 2, "figma/2-1.png"));
    }

    [Fact]
    public async Task A_sites_comments_are_kept_in_step_with_its_figma_files_both_ways_without_echoes()
    {
        InstallMe();
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var projectId = (await Scenario.CreateProjectAsync(admin, org.Id)).Id;
        using var _a = admin;
        await admin.PutJsonAsync($"/api/orgs/{org.Id}/figma", new { token = "figd_renders" }).ExpectAsync(HttpStatusCode.OK);
        var key = Key();
        InstallPrototype(key, () => "700");

        // Figma's comments on the file: what it has, what Pinmeld posts, and what Pinmeld deletes.
        var figma = new List<Dictionary<string, object?>>();
        var next = 100;
        Dictionary<string, object?> FigmaComment(string id, string? parent, string message, string user, object? meta = null) => new()
        {
            ["id"] = id, ["parent_id"] = parent ?? "", ["message"] = message, ["created_at"] = "2026-12-13T09:00:00Z", ["resolved_at"] = null,
            ["user"] = new { id = user, handle = user == "u-dana" ? "dana" : "pinmeld", img_url = "https://s3.figma.test/dana.png" }, ["client_meta"] = meta,
        };
        factory.Outbound.Responders[$"{Api}/v1/files/{key}/comments"] = (request, body) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                lock (figma)
                {
                    return Json(new { comments = figma.ToList() });
                }
            }

            if (request.Method == HttpMethod.Delete)
            {
                return Json(new { });
            }

            var posted = JsonDocument.Parse(body).RootElement;
            var parent = posted.TryGetProperty("comment_id", out var p) ? p.GetString() : null;
            var made = FigmaComment($"c{next++}", parent, posted.GetProperty("message").GetString()!, "u-pinmeld",
                posted.TryGetProperty("client_meta", out var meta) ? JsonSerializer.Deserialize<object>(meta.GetRawText()) : null);
            lock (figma)
            {
                figma.Add(made);
            }

            return Json(made);
        };

        // A site in General can't sync: comments from Figma need a product.
        using (var general = await admin.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = $"General {Guid.NewGuid():N}", kind = "site" }))
        {
            var generalId = (await general.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id;
            await admin.PostJsonAsync($"/api/figma/sites/{generalId}", new { url = $"https://www.figma.com/proto/{key}/Shop" }).ExpectAsync(HttpStatusCode.Created);
            await admin.PutJsonAsync($"/api/figma/sites/{generalId}/sync", new { syncComments = true }).ExpectAsync(HttpStatusCode.Conflict);
        }

        using var created = await admin.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = $"Shop {Guid.NewGuid():N}", kind = "site", projectId });
        var siteId = (await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id;
        await admin.PostJsonAsync($"/api/figma/sites/{siteId}", new { url = $"https://www.figma.com/proto/{key}/Shop" }).ExpectAsync(HttpStatusCode.Created);
        var siteUrl = (await (await admin.GetAsync(new Uri($"/api/docs/{siteId}/site", UriKind.Relative))).ReadAsync<SiteDto>()).Url;

        // Dana commented in Figma on Product, and replied to herself.
        lock (figma)
        {
            figma.Add(FigmaComment("c1", null, "Price is too small", "u-dana", new { node_id = "2:2", node_offset = new { x = 100.0, y = 200.0 } }));
            figma.Add(FigmaComment("c2", "c1", "And grey", "u-dana"));
        }

        using (var on = await admin.PutJsonAsync($"/api/figma/sites/{siteId}/sync", new { syncComments = true }))
        {
            var sync = await on.ReadAsync<FigmaSyncDto>();
            Assert.Equal((true, false, true), (sync.SyncComments, sync.Webhook, sync.CanSync)); // no https address for Figma to call here
        }

        var syncs = factory.Services.GetRequiredService<Pinmeld.Api.Features.Figma.FigmaCommentSyncService>();
        await syncs.RunOneAsync(siteId, CancellationToken.None);

        async Task<List<SyncedCommentDto>> PageAsync(string path)
        {
            using var page = await admin.GetAsync(new Uri($"/api/live/annotations?url={Uri.EscapeDataString($"http://localhost{siteUrl}{path}")}", UriKind.Relative));
            return [.. (await page.ReadAsync<List<SyncedPageDto>>()).SelectMany(p => p.Annotations)];
        }

        var fromFigma = Assert.Single(await PageAsync("2-2.html"));
        Assert.Equal(("Price is too small", "Figma", "dana", Guid.Empty), (fromFigma.Body, fromFigma.Via, fromFigma.Author.DisplayName, fromFigma.Author.Id));
        Assert.Equal(0.25, fromFigma.Geometry.GetProperty("point").GetProperty("x").GetDouble()); // 100 of the frame's 400
        var danaReply = Assert.Single(fromFigma.Replies);
        Assert.Equal(("And grey", "dana"), (danaReply.Body, danaReply.Author.DisplayName));

        // Pinmeld replies and comments go to Figma, signed, as the admin has no Figma account of their own.
        await admin.PostJsonAsync($"/api/annotations/{fromFigma.Id}/replies", new { body = "Fixing it" }).ExpectAsync(HttpStatusCode.Created);
        using (var mine = await admin.PostJsonAsync($"/api/projects/{projectId}/live/annotations", new
        {
            url = $"http://localhost{siteUrl}", kind = "Pin", body = "Hero needs a photo", viewportWidth = 1000,
            anchor = new { element = new { path = new[] { "main.frame" }, tag = "main", box = new { x = 300, y = 0, width = 400, height = 800 } } },
            geometry = new { kind = "Pin", point = new { x = 0.5, y = 0.25 } },
        }))
        {
            mine.EnsureSuccessStatusCode();
        }

        await syncs.RunOneAsync(siteId, CancellationToken.None);
        Dictionary<string, object?>[] Posted()
        {
            lock (figma)
            {
                return [.. figma.Where(c => (string)c["id"]! is not ("c1" or "c2"))];
            }
        }

        var posts = Posted();
        Assert.Equal(2, posts.Length);
        var reply = posts.Single(c => (string)c["parent_id"]! == "c1");
        Assert.StartsWith("Fixing it\n\n— ", (string)reply["message"]!);
        Assert.EndsWith(" via Pinmeld", (string)reply["message"]!);
        var hero = posts.Single(c => (string)c["parent_id"]! == "");
        var at = JsonSerializer.Serialize(hero["client_meta"]);
        Assert.Contains("\"node_id\":\"2:1\"", at);
        Assert.Contains("\"x\":200", at); // the frame is centred in a 1000px window: 300 + 200 - 300
        Assert.Contains("\"y\":200", at);

        // What Pinmeld posted isn't brought back.
        await syncs.RunOneAsync(siteId, CancellationToken.None);
        Assert.Equal(["Hero needs a photo"], (await PageAsync("")).Select(c => c.Body));
        Assert.Equal(["And grey", "Fixing it"], (await PageAsync("2-2.html")).Single().Replies.Select(r => r.Body).Order());
        Assert.Equal(2, Posted().Length);

        // Resolved in Pinmeld: said in Figma. Resolved in Figma: resolved in Pinmeld.
        await admin.PatchJsonAsync($"/api/annotations/{fromFigma.Id}", new { version = fromFigma.Version, status = "Resolved" }).ExpectAsync(HttpStatusCode.OK);
        lock (figma)
        {
            figma.Single(c => (string)c["id"]! == (string)hero["id"]!)["resolved_at"] = "2026-12-13T10:00:00Z";
        }

        await syncs.RunOneAsync(siteId, CancellationToken.None);
        Assert.Contains(Posted(), c => (string)c["parent_id"]! == "c1" && ((string)c["message"]!).StartsWith("Resolved in Pinmeld by ", StringComparison.Ordinal));
        Assert.Equal("Resolved", (await PageAsync("")).Single().Status);
        await syncs.RunOneAsync(siteId, CancellationToken.None);
        Assert.Equal(3, Posted().Length); // said once

        // Deleting Pinmeld's reply deletes it in Figma.
        var fixing = (await PageAsync("2-2.html")).Single().Replies.Single(r => r.Body == "Fixing it");
        await admin.DeleteAsync(new Uri($"/api/replies/{fixing.Id}?version={fixing.Version}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NoContent);
        await syncs.RunOneAsync(siteId, CancellationToken.None);
        Assert.Contains(factory.Outbound.To($"{Api}/v1/files/{key}/comments/{reply["id"]}"), r => r.Request.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task Figmas_webhook_is_believed_only_with_its_passcode()
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        using var _a = admin;
        using var created = await admin.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = $"Hooked {Guid.NewGuid():N}", kind = "site" });
        var siteId = (await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id;
        var webhookId = $"{Random.Shared.Next(1_000_000, 9_999_999)}";
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Pinmeld.Infrastructure.Persistence.PinmeldDbContext>();
            var secrets = scope.ServiceProvider.GetRequiredService<Pinmeld.Api.Features.Notifications.IntegrationSecrets>();
            db.FigmaSiteSources.Add(new Pinmeld.Domain.Figma.FigmaSiteSource
            {
                DocId = siteId, OrganizationId = org.Id, FileKey = Key(), FileName = "Shop", ImportedByUserId = Guid.NewGuid(), SyncComments = true,
                WebhookId = webhookId, ProtectedWebhookPasscode = secrets.Protect("right-passcode"),
            });
            await db.SaveChangesAsync();
        }

        // Figma's servers send no cookie, no CSRF header and no Origin.
        using var figma = factory.CreateClient();
        async Task<HttpStatusCode> SendAsync(object body)
        {
            using var response = await figma.PostAsync(new Uri("/api/figma/webhook", UriKind.Relative),
                new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(new { event_type = "FILE_COMMENT", webhook_id = webhookId, passcode = "wrong" }));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(new { event_type = "FILE_COMMENT", webhook_id = "123", passcode = "right-passcode" }));
        Assert.Equal(HttpStatusCode.OK, await SendAsync(new { event_type = "PING", webhook_id = webhookId, passcode = "right-passcode" }));
        Assert.Equal(HttpStatusCode.OK, await SendAsync(new { event_type = "FILE_COMMENT", webhook_id = webhookId, passcode = "right-passcode", file_key = "x" }));
    }

    /// <summary>
    /// A fake Figma prototype: a notes page, then a flow page starting at Home (2:1), whose button goes to Product (2:2),
    /// which goes Back and (old-style) to About (2:3).
    /// </summary>
    private void InstallPrototype(string key, Func<string> version)
    {
        static object Box(double x, double y, double w, double h) => new { x, y, width = w, height = h };
        static object Click(params object[] actions) => new { trigger = new { type = "ON_CLICK" }, actions };
        factory.Outbound.Responders[$"{Api}/v1/files/{key}"] = (_, _) => Json(new
        {
            name = "Shop", version = version(),
            document = new
            {
                children = new object[]
                {
                    new { id = "0:1", name = "Notes", type = "CANVAS", children = new object[] { new { id = "9:1", name = "Scratch", type = "FRAME", absoluteBoundingBox = Box(0, 0, 10, 10) } } },
                    new
                    {
                        id = "0:2", name = "Flow", type = "CANVAS", flowStartingPoints = new[] { new { nodeId = "2:1", name = "Start" } },
                        children = new object[]
                        {
                            new { id = "2:2", name = "Product", type = "FRAME", absoluteBoundingBox = Box(2000, 0, 400, 800) },
                            new { id = "2:1", name = "Home", type = "FRAME", absoluteBoundingBox = Box(1000, 0, 400, 800) },
                            new { id = "2:3", name = "About", type = "FRAME", absoluteBoundingBox = Box(3000, 0, 400, 800) },
                        },
                    },
                },
            },
        });
        factory.Outbound.Responders[$"{Api}/v1/files/{key}/nodes"] = (_, _) => Json(new
        {
            nodes = new Dictionary<string, object>
            {
                ["2:1"] = new { document = new
                {
                    id = "2:1", type = "FRAME", absoluteBoundingBox = Box(1000, 0, 400, 800), children = new object[]
                    {
                        new
                        {
                            id = "3:1", name = "Button", type = "INSTANCE", absoluteBoundingBox = Box(1020, 100, 120, 40),
                            interactions = new[] { Click(new { type = "NODE", destinationId = "2:2", navigation = "NAVIGATE" }) },
                            children = new object[] { new { id = "3:2", type = "TEXT", characters = "Shop now", absoluteBoundingBox = Box(1030, 110, 100, 20), style = new { fontSize = 16.0 } } },
                        },
                        new
                        {
                            id = "3:3", name = "Docs link", type = "RECTANGLE", absoluteBoundingBox = Box(1020, 200, 80, 20),
                            interactions = new[] { Click(new { type = "URL", url = "https://example.com/docs" }) },
                        },
                        new
                        {
                            id = "3:4", name = "Bad link", type = "RECTANGLE", absoluteBoundingBox = Box(1020, 300, 80, 20),
                            interactions = new[] { Click(new { type = "URL", url = "javascript:alert(1)" }) },
                        },
                        new { id = "3:5", name = "Hidden", type = "RECTANGLE", visible = false, absoluteBoundingBox = Box(1020, 400, 80, 20), transitionNodeID = "2:3" },
                    },
                } },
                ["2:2"] = new { document = new
                {
                    id = "2:2", type = "FRAME", absoluteBoundingBox = Box(2000, 0, 400, 800), children = new object[]
                    {
                        new { id = "4:1", name = "Back arrow", type = "VECTOR", absoluteBoundingBox = Box(2010, 10, 24, 24), interactions = new[] { Click(new { type = "BACK" }) } },
                        new { id = "4:2", name = "About", type = "FRAME", absoluteBoundingBox = Box(2010, 700, 100, 30), transitionNodeID = "2:3" },
                    },
                } },
                ["2:3"] = new { document = new
                {
                    id = "2:3", type = "FRAME", absoluteBoundingBox = Box(3000, 0, 400, 800), children = new object[]
                    {
                        new { id = "5:1", type = "TEXT", characters = "<script>alert(1)</script> & more", absoluteBoundingBox = Box(3010, 10, 300, 40), style = new { fontSize = 20.0 } },
                    },
                } },
            },
        });
        factory.Outbound.Responders[$"{Api}/v1/images/{key}"] = (request, _) =>
        {
            var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
            return Json(new { err = (string?)null, images = query["ids"]!.Split(',').ToDictionary(id => id, id => $"{ImageHost}/{key}/{query["version"]}/{id.Replace(':', '-')}.png") });
        };
        factory.Outbound.Responders[$"{ImageHost}/{key}/"] = (request, _) =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Png(request.RequestUri!.AbsolutePath)) };
    }

    private async Task<byte[]> SiteBytesAsync(Guid siteId, int version, string path)
    {
        var store = factory.Services.GetRequiredService<Pinmeld.Api.Features.Media.IMediaStore>();
        await using var file = await store.GetAsync(SiteUploads.FileKey(siteId, version, path), null, null, CancellationToken.None);
        Assert.NotNull(file);
        using var copy = new MemoryStream();
        await file!.Content.CopyToAsync(copy);
        return copy.ToArray();
    }

    private async Task<string> SiteFileAsync(Guid siteId, int version, string path) => Encoding.UTF8.GetString(await SiteBytesAsync(siteId, version, path));

    private static async Task<string> ImageAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(new Uri(url, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("default-src 'none'; sandbox", response.Headers.GetValues("Content-Security-Policy").Single());
        return Encoding.UTF8.GetString((await response.Content.ReadAsByteArrayAsync())[4..]);
    }
}
