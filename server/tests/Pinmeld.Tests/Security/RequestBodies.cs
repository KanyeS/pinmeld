using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Pinmeld.Tests.Security;

/// <summary>
/// A body and query each endpoint accepts, made from the API's own description: without them a request is refused as
/// invalid before anyone asks whose thing it is.
/// </summary>
internal sealed partial class RequestBodies(JsonNode document)
{
    public static async Task<RequestBodies> LoadAsync(HttpClient client) =>
        new(JsonNode.Parse(await client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative)))!);

    public HttpContent For(Route route)
    {
        var content = Operation(route)?["requestBody"]?["content"]?.AsObject().FirstOrDefault();
        return content is { Key: not null, Value: { } described } && content.Value.Key.Contains("json", StringComparison.Ordinal)
            ? JsonContent.Create(Example(described["schema"]))
            : JsonContent.Create(new { });
    }

    /// <summary>The query string with what the endpoint can't do without.</summary>
    public string QueryFor(Route route)
    {
        var required = (Operation(route)?["parameters"]?.AsArray() ?? [])
            .Where(p => p!["in"]!.GetValue<string>() == "query" && p["required"]?.GetValue<bool>() == true)
            .Select(p => $"{p!["name"]}={Uri.EscapeDataString(Example(p["schema"])!.ToString())}");
        return string.Join('&', required) is { Length: > 0 } query ? $"?{query}" : "";
    }

    private JsonNode? Operation(Route route) => document["paths"]!.AsObject()
        .FirstOrDefault(p => p.Key == Constraint().Replace(route.Pattern, "}").TrimEnd('/')).Value?[route.Method.ToLowerInvariant()];

    [GeneratedRegex(@":[^}/]+\}")]
    private static partial Regex Constraint();

    private JsonNode? Example(JsonNode? schema)
    {
        if (schema?["$ref"]?.GetValue<string>() is { } reference)
        {
            return Example(document["components"]!["schemas"]![reference.Split('/')[^1]]);
        }

        if (schema?["enum"]?.AsArray() is { Count: > 0 } values)
        {
            return values.First(v => v is not null)!.DeepClone();
        }

        if (schema?["oneOf"]?.AsArray() is { Count: > 0 } options)
        {
            return Example(options[^1]);
        }

        var type = schema?["type"] is JsonArray types ? types.Select(t => t!.GetValue<string>()).First(t => t != "null") : schema?["type"]?.GetValue<string>();
        return type switch
        {
            "string" when schema!["format"]?.GetValue<string>() == "uuid" => Guid.NewGuid().ToString(),
            "string" when schema!["format"]?.GetValue<string>() == "date-time" => "2027-01-31T00:00:00Z",
            "string" => "x",
            "integer" or "number" => schema!["minimum"]?.DeepClone() ?? 1,
            "boolean" => true,
            "array" => new JsonArray(),
            _ => new JsonObject((schema?["properties"]?.AsObject() ?? []).Select(p =>
                KeyValuePair.Create(p.Key, p.Key == "email" ? "someone@example.test" : Example(p.Value)))),
        };
    }
}
