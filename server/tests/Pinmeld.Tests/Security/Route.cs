using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Security;

/// <summary>One method of one route the server maps, such as <c>GET /api/docs/{docId:guid}</c>.</summary>
internal sealed partial record Route(string Method, RouteEndpoint Endpoint)
{
    public string Pattern { get; } = "/" + Endpoint.RoutePattern.RawText!.TrimStart('/');

    public string Name => $"{Method} {Pattern}";

    public bool IsAnonymous => Endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;

    public bool RequiresSignIn => !IsAnonymous
        && (Endpoint.Metadata.GetMetadata<IAuthorizeData>() is not null || Endpoint.Metadata.GetMetadata<AuthorizationPolicy>() is not null);

    /// <summary>The names in the pattern's braces, such as <c>docId</c>.</summary>
    public IReadOnlyList<string> Parameters { get; } = [.. Endpoint.RoutePattern.Parameters.Select(p => p.Name)];

    /// <summary>
    /// An address the route answers, with each parameter's value from <paramref name="value"/>. Where that has none (null), a
    /// made-up one that fits: an id of nothing, or 1.
    /// </summary>
    public string Path(Func<string, string?> value) => Parameter().Replace(Pattern, match =>
        value(match.Groups["name"].Value) is { } known ? Uri.EscapeDataString(known)
        : match.Groups["rule"].Value.Contains("int", StringComparison.Ordinal) ? "1"
        : Guid.NewGuid().ToString());

    [GeneratedRegex(@"\{\*{0,2}(?<name>\w+)(?<rule>[^}]*)\}")]
    private static partial Regex Parameter();

    /// <summary>Every route of the app under test. A route without methods (a hub, a health check) is listed as <c>ANY</c>.</summary>
    public static IReadOnlyList<Route> All(PinmeldApiFactory factory) =>
    [
        .. factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods is { Count: > 0 } methods ? methods : ["ANY"]).Select(m => new Route(m, e)))
            .DistinctBy(r => r.Name)
            .OrderBy(r => r.Pattern, StringComparer.Ordinal).ThenBy(r => r.Method, StringComparer.Ordinal),
    ];
}
