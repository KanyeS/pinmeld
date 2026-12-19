using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Sites;
using Pinmeld.Tests.Features;
using Pinmeld.Tests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;

namespace Pinmeld.Tests.Mcp;

/// <summary>An assistant adds a recording it made to a doc: a one-off token, then curl from the person's terminal.</summary>
public sealed partial class McpTests
{
    private static async Task<HttpResponseMessage> UploadVideoWithTokenAsync(HttpClient client, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/docs/videos/uploads", UriKind.Relative)) { Content = new ByteArrayContent(DocVideoTests.WebM) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("video/webm");
        request.Headers.Add(UploadTokens.Header, token);
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task An_assistant_adds_its_recording_to_a_doc()
    {
        var (admin, orgId, commenter) = await MemberAsync("Commenter");
        var (viewer, _) = await Scenario.AddProjectMemberAsync(factory, admin, orgId, "Viewer");
        await using var asCommenter = await ConnectAsync((await SignInAppAsync(commenter)).AccessToken);
        await using var asViewer = await ConnectAsync((await SignInAppAsync(viewer)).AccessToken);

        using var created = JsonDocument.Parse(Text(await asCommenter.CallToolAsync("create_doc", new Dictionary<string, object?>
        {
            ["orgId"] = orgId, ["title"] = "Checkout walkthrough", ["content"] = "Watch:",
        })));
        var docId = created.RootElement.GetProperty("id").GetGuid();

        using var ticket = JsonDocument.Parse(Text(await asCommenter.CallToolAsync("get_doc_video_upload_url", new Dictionary<string, object?> { ["docId"] = docId })));
        var token = ticket.RootElement.GetProperty("token").GetString()!;
        Assert.Equal("http://localhost/api/docs/videos/uploads", ticket.RootElement.GetProperty("uploadUrl").GetString());
        Assert.Contains("--data-binary @video.webm", ticket.RootElement.GetProperty("command").GetString(), StringComparison.Ordinal);

        // From the terminal: no sign-in, just the token.
        using var terminal = factory.CreateClient();
        using (var uploaded = await UploadVideoWithTokenAsync(terminal, token))
        {
            var video = await uploaded.ReadAsync<DocVideoDto>(HttpStatusCode.Created);
            Assert.StartsWith($"![[video:/api/docs/{docId}/videos/", video.Embed, StringComparison.Ordinal);
            using var played = await viewer.GetAsync(new Uri(video.Url, UriKind.Relative));
            Assert.Equal(DocVideoTests.WebM, await played.Content.ReadAsByteArrayAsync());
        }

        await UploadVideoWithTokenAsync(terminal, token + "x").ExpectAsync(HttpStatusCode.Unauthorized);

        var denied = await asViewer.CallToolAsync("get_doc_video_upload_url", new Dictionary<string, object?> { ["docId"] = docId });
        Assert.True(denied.IsError);
        Assert.Contains("Commenter or above", Text(denied), StringComparison.Ordinal);
        var mov = await asCommenter.CallToolAsync("get_doc_video_upload_url", new Dictionary<string, object?> { ["docId"] = docId, ["format"] = "mov" });
        Assert.True(mov.IsError);

        admin.Dispose();
        commenter.Dispose();
        viewer.Dispose();
    }

    [Fact]
    public void A_sites_upload_token_doesnt_work_for_a_docs_video()
    {
        var protection = new EphemeralDataProtectionProvider();
        var (token, _) = new SiteUploadTokens(protection, TimeProvider.System).Issue(Guid.NewGuid(), Guid.NewGuid());
        Assert.Null(new DocVideoUploadTokens(protection, TimeProvider.System).Read(token));
    }
}
