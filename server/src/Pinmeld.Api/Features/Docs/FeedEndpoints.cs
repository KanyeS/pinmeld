using Pinmeld.Api.Access;
using Pinmeld.Domain.Authorization;

namespace Pinmeld.Api.Features.Docs;

/// <summary>RSS and Atom feeds shown in docs (<c>![[feed:https://…]]</c>), read by the server so the reader's browser never fetches them itself.</summary>
internal static class FeedEndpoints
{
    public static IEndpointRouteBuilder MapFeedEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/orgs/{orgId:guid}/feed", FeedAsync).WithTags("Docs").RequireAuthorization()
            .Produces<FeedResponse>()
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .WithSummary("An RSS or Atom feed's newest entries, as plain text, for a doc (![[feed:…]]): ?url= (a feed, or a page that names one)");
        return app;
    }

    private static async Task<IResult> FeedAsync(Guid orgId, string? url, AccessService access, FeedReader reader, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) || url!.Length > 2000)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["url"] = ["Give the feed's http or https address."] });
        }

        try
        {
            return TypedResults.Ok(await reader.ReadAsync(uri, ct));
        }
        catch (FeedException e)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: e.Message);
        }
    }
}
