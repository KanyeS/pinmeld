using System.Net;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Api;

[Collection(ApiTestGroup.Name)]
public sealed class ViewerFallbackTests(PinmeldApiFactory factory)
{
    [Theory]
    [InlineData("/api/does-not-exist")]
    [InlineData("/auth/nope")]
    [InlineData("/connect/nope")]
    public async Task Unknown_server_routes_are_404_never_the_spa(string path)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public void Viewer_policy_frames_only_video_players()
    {
        const string policy = Pinmeld.Api.Hosting.ViewerApp.ViewerPolicy;

        Assert.Contains("; frame-src https://www.youtube-nocookie.com https://player.vimeo.com;", policy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-eval", policy, StringComparison.Ordinal);
        Assert.Contains("media-src 'self' https:;", policy, StringComparison.Ordinal);
        // PNG exports (diagrams, boards) draw their SVG through a blob: URL.
        Assert.Contains("img-src 'self' data: blob: https:;", policy, StringComparison.Ordinal);
    }
}
