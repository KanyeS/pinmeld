using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Pinmeld.Api.Features.Issues;

namespace Pinmeld.Api.Features.Figma;

/// <summary>
/// How to call Figma: an OAuth access token (someone's connected account) or a personal access token (the organisation's
/// shared one), which Figma takes in different headers. <see cref="Account"/>: whose connected account it is, if anyone's.
/// </summary>
internal sealed record FigmaAuth(string Token, bool PersonalAccessToken, Pinmeld.Domain.Issues.TrackerAccount? Account = null);

/// <summary>Figma said no. <see cref="RetryAfter"/> and <see cref="LowSeat"/> are set when it was a rate limit.</summary>
internal sealed class FigmaException(string message, HttpStatusCode? status = null, TimeSpan? retryAfter = null, bool lowSeat = false)
    : HttpRequestException(message, null, status)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;

    /// <summary>The account has a View or Collab seat, which Figma gives only a few file reads and renders a month.</summary>
    public bool LowSeat { get; } = lowSeat;
}

/// <summary>A file's name and version, from its metadata (a cheap call).</summary>
internal sealed record FigmaFileMeta(string Name, string Version, DateTime? LastModified);

/// <summary>A top-level frame on one of a file's pages.</summary>
internal sealed record FigmaFrameInfo(string NodeId, string Name, string Page, double Width, double Height);

/// <summary>A Figma comment. Where it is: <paramref name="NodeId"/> and an offset in that node, or (without a node) a point on the Figma page.</summary>
internal sealed record FigmaCommentInfo(
    string Id, string? ParentId, string Message, string UserId, string UserHandle, string? UserAvatar, DateTime CreatedAt, DateTime? ResolvedAt,
    string? NodeId, double? X, double? Y);

internal sealed record FigmaFileFrames(FigmaFileMeta Meta, IReadOnlyList<FigmaFrameInfo> Frames);

/// <summary>
/// Figma's REST API, as far as Pinmeld uses it. Figma limits file reads and renders hard (see <see cref="FigmaException.LowSeat"/>),
/// so callers keep what comes back and only ask again when the file's version changes.
/// </summary>
internal sealed partial class FigmaClient(IHttpClientFactory http)
{
    public const string HttpClientName = "figma";

    /// <summary>Rendered frames are downloaded from Figma's image host; no bigger than this.</summary>
    public const long MaxImageBytes = 40L * 1024 * 1024;

    private const string Api = TrackerOAuth.FigmaApi;

    public static void Configure(IServiceCollection services)
    {
        services.AddHttpClient(HttpClientName, c =>
        {
            c.Timeout = TimeSpan.FromSeconds(60);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Pinmeld");
            c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        });
        services.AddSingleton<FigmaClient>();
    }

    /// <summary>The file key in a Figma address (<c>figma.com/design/KEY/…</c>, <c>/file/</c>, <c>/proto/</c>, <c>/board/</c>), or a bare key.</summary>
    public static string? FileKey(string? text)
    {
        var value = text?.Trim() ?? "";
        if (BareKey().IsMatch(value))
        {
            return value;
        }

        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            && (uri.Host.Equals("figma.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".figma.com", StringComparison.OrdinalIgnoreCase))
            && FileUrlPath().Match(uri.AbsolutePath) is { Success: true } m
            ? m.Groups[1].Value
            : null;
    }

    /// <summary>The node id in a Figma address's <c>node-id</c> (written <c>12-34</c> there, <c>12:34</c> in the API).</summary>
    public static string? NodeId(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri)
        && System.Web.HttpUtility.ParseQueryString(uri.Query)["node-id"] is { Length: > 0 and <= 64 } id
        && NodeIdPattern().IsMatch(id.Replace('-', ':'))
            ? id.Replace('-', ':')
            : null;

    public static bool ValidNodeId(string? id) => id is { Length: > 0 and <= 64 } && NodeIdPattern().IsMatch(id);

    /// <summary>Who the token belongs to: Figma's id for the account and its handle.</summary>
    public async Task<(string Id, string Handle)> MeAsync(FigmaAuth auth, CancellationToken ct)
    {
        var me = await GetAsync(auth, "/v1/me", ct);
        return (me?["id"]?.GetValue<string>() ?? throw new FigmaException("Figma didn't say who the token belongs to."),
            me["handle"]?.GetValue<string>() ?? me["email"]?.GetValue<string>() ?? "Figma");
    }

    /// <summary>The file's name and version, without its content.</summary>
    public async Task<FigmaFileMeta> MetaAsync(FigmaAuth auth, string fileKey, CancellationToken ct)
    {
        var file = (await GetAsync(auth, $"/v1/files/{E(fileKey)}/meta", ct))?["file"] ?? throw new FigmaException("Figma sent no file details.");
        return new FigmaFileMeta(
            file["name"]?.GetValue<string>() ?? fileKey,
            file["version"]?.GetValue<string>() ?? "",
            Date(file["last_touched_at"]));
    }

    /// <summary>The file's pages and the frames at the top of each (two levels deep: no more of the file is read).</summary>
    public async Task<FigmaFileFrames> FramesAsync(FigmaAuth auth, string fileKey, CancellationToken ct)
    {
        var file = await GetAsync(auth, $"/v1/files/{E(fileKey)}?depth=2", ct) ?? throw new FigmaException("Figma sent an empty file.");
        var meta = new FigmaFileMeta(file["name"]?.GetValue<string>() ?? fileKey, file["version"]?.GetValue<string>() ?? "", Date(file["lastModified"]));
        var frames = new List<FigmaFrameInfo>();
        foreach (var page in file["document"]?["children"]?.AsArray() ?? [])
        {
            var pageName = page?["name"]?.GetValue<string>() ?? "";
            foreach (var node in page?["children"]?.AsArray() ?? [])
            {
                var type = node?["type"]?.GetValue<string>();
                if (type is not ("FRAME" or "COMPONENT" or "COMPONENT_SET" or "SECTION") || node!["id"]?.GetValue<string>() is not { } id)
                {
                    continue;
                }

                var box = node["absoluteBoundingBox"];
                frames.Add(new FigmaFrameInfo(id, node["name"]?.GetValue<string>() ?? id, pageName,
                    box?["width"]?.GetValue<double>() ?? 0, box?["height"]?.GetValue<double>() ?? 0));
            }
        }

        return new FigmaFileFrames(meta, frames);
    }

    /// <summary>The file's pages and what's at the top of each, as Figma sends it (two levels deep).</summary>
    public async Task<JsonNode> PagesAsync(FigmaAuth auth, string fileKey, CancellationToken ct) =>
        await GetAsync(auth, $"/v1/files/{E(fileKey)}?depth=2", ct) ?? throw new FigmaException("Figma sent an empty file.");

    /// <summary>Whole nodes of the file (each with everything in it), at <paramref name="version"/> if given, by id.</summary>
    public async Task<IReadOnlyDictionary<string, JsonNode>> NodesAsync(
        FigmaAuth auth, string fileKey, IReadOnlyCollection<string> nodeIds, string? version, CancellationToken ct)
    {
        var path = $"/v1/files/{E(fileKey)}/nodes?ids={E(string.Join(',', nodeIds))}" + (version is { Length: > 0 } ? $"&version={E(version)}" : "");
        var nodes = (await GetAsync(auth, path, ct))?["nodes"]?.AsObject() ?? [];
        var found = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var (id, node) in nodes)
        {
            if (node?["document"] is { } document)
            {
                found[id] = document;
            }
        }

        return found;
    }

    /// <summary>Every comment on the file, replies included, oldest first.</summary>
    public async Task<IReadOnlyList<FigmaCommentInfo>> CommentsAsync(FigmaAuth auth, string fileKey, CancellationToken ct)
    {
        var comments = (await GetAsync(auth, $"/v1/files/{E(fileKey)}/comments", ct))?["comments"]?.AsArray() ?? [];
        return [.. comments.OfType<JsonNode>().Select(Comment).OfType<FigmaCommentInfo>().OrderBy(c => c.CreatedAt)];
    }

    /// <summary>Posts a comment, at a point of a frame, or a reply to <paramref name="replyTo"/> (a comment, never a reply). Gives the new comment.</summary>
    public async Task<FigmaCommentInfo> PostCommentAsync(
        FigmaAuth auth, string fileKey, string message, string? replyTo, (string NodeId, double X, double Y)? at, CancellationToken ct)
    {
        var body = new JsonObject { ["message"] = message };
        if (replyTo is not null)
        {
            body["comment_id"] = replyTo;
        }
        else if (at is { } point)
        {
            body["client_meta"] = new JsonObject { ["node_id"] = point.NodeId, ["node_offset"] = new JsonObject { ["x"] = point.X, ["y"] = point.Y } };
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Api}/v1/files/{E(fileKey)}/comments")
        {
            Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"),
        };
        return Comment(await SendAsync(auth, request, ct)) ?? throw new FigmaException("Figma didn't say which comment it made.");
    }

    /// <summary>Deletes a comment; Figma lets only the account that wrote it.</summary>
    public async Task DeleteCommentAsync(FigmaAuth auth, string fileKey, string commentId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"{Api}/v1/files/{E(fileKey)}/comments/{E(commentId)}");
        await SendAsync(auth, request, ct);
    }

    /// <summary>Asks Figma to tell <paramref name="endpoint"/> about the file's new comments. Gives the webhook's id.</summary>
    public async Task<string> CreateWebhookAsync(FigmaAuth auth, string fileKey, string endpoint, string passcode, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["event_type"] = "FILE_COMMENT", ["context"] = "file", ["context_id"] = fileKey, ["endpoint"] = endpoint, ["passcode"] = passcode,
            ["description"] = "Pinmeld: comments on the site built from this file",
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Api}/v2/webhooks")
        {
            Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"),
        };
        var answer = await SendAsync(auth, request, ct);
        return answer?["id"]?.ToString() is { Length: > 0 } id ? id : throw new FigmaException("Figma didn't say which webhook it made.");
    }

    public async Task DeleteWebhookAsync(FigmaAuth auth, string webhookId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"{Api}/v2/webhooks/{E(webhookId)}");
        await SendAsync(auth, request, ct);
    }

    private static FigmaCommentInfo? Comment(JsonNode? c)
    {
        if (c?["id"]?.ToString() is not { Length: > 0 } id)
        {
            return null;
        }

        var meta = c["client_meta"];
        var offset = meta?["node_offset"];
        return new FigmaCommentInfo(
            id,
            c["parent_id"]?.ToString() is { Length: > 0 } parent ? parent : null,
            c["message"]?.GetValue<string>() ?? "",
            c["user"]?["id"]?.ToString() ?? "",
            c["user"]?["handle"]?.GetValue<string>() ?? "Someone",
            c["user"]?["img_url"]?.GetValue<string>(),
            Date(c["created_at"]) ?? DateTime.UnixEpoch,
            Date(c["resolved_at"]),
            meta?["node_id"]?.GetValue<string>(),
            offset?["x"]?.GetValue<double>() ?? meta?["x"]?.GetValue<double>(),
            offset?["y"]?.GetValue<double>() ?? meta?["y"]?.GetValue<double>());
    }

    /// <summary>Renders frames as PNGs at <paramref name="scale"/> and gives the addresses to download them from (null where a render failed).</summary>
    public async Task<IReadOnlyDictionary<string, string?>> RenderAsync(
        FigmaAuth auth, string fileKey, IReadOnlyCollection<string> nodeIds, double scale, string? version, CancellationToken ct)
    {
        var path = $"/v1/images/{E(fileKey)}?format=png&scale={scale.ToString(CultureInfo.InvariantCulture)}&ids={E(string.Join(',', nodeIds))}"
            + (version is { Length: > 0 } ? $"&version={E(version)}" : "");
        var answer = await GetAsync(auth, path, ct);
        if (answer?["err"] is JsonValue err && err.ToString() is { Length: > 0 } message)
        {
            throw new FigmaException($"Figma couldn't render the frames: {message}");
        }

        var images = answer?["images"]?.AsObject() ?? [];
        return nodeIds.ToDictionary(id => id, id => images[id] is JsonValue v && v.TryGetValue<string>(out var url) ? url : null);
    }

    /// <summary>Downloads a rendered frame from Figma's image host (an address Figma just gave).</summary>
    public async Task<byte[]> DownloadAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new FigmaException("Figma gave an image address that isn't https.");
        }

        using var client = http.CreateClient(HttpClientName);
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new FigmaException($"Figma's image host answered {(int)response.StatusCode}.", response.StatusCode);
        }

        if (response.Content.Headers.ContentLength > MaxImageBytes)
        {
            throw new FigmaException("The rendered frame is too big to keep.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxImageBytes)
            {
                throw new FigmaException("The rendered frame is too big to keep.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private async Task<JsonNode?> GetAsync(FigmaAuth auth, string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Api + path);
        return await SendAsync(auth, request, ct);
    }

    internal async Task<JsonNode?> SendAsync(FigmaAuth auth, HttpRequestMessage request, CancellationToken ct)
    {
        if (auth.PersonalAccessToken)
        {
            request.Headers.Add("X-Figma-Token", auth.Token);
        }
        else
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
        }

        using var client = http.CreateClient(HttpClientName);
        using var response = await client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (response.IsSuccessStatusCode)
        {
            return text.Length == 0 ? null : JsonNode.Parse(text);
        }

        throw Failure(response, text);
    }

    internal static FigmaException Failure(HttpResponseMessage response, string text)
    {
        var detail = Message(text);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var low = response.Headers.TryGetValues("X-Figma-Rate-Limit-Type", out var types) && types.Contains("low", StringComparer.OrdinalIgnoreCase);
            var wait = response.Headers.RetryAfter?.Delta
                ?? (response.Headers.TryGetValues("Retry-After", out var values) && int.TryParse(values.FirstOrDefault(), out var s) ? TimeSpan.FromSeconds(s) : null);
            return new FigmaException(low
                ? "Figma's limit for this account is used up. Accounts with a View or Collab seat get only a few file reads a month: use an account with a Full or Dev seat for Pinmeld's renders."
                : $"Figma is limiting requests; try again{(wait is { } w ? $" in {Math.Ceiling(w.TotalMinutes)} min" : " later")}.",
                response.StatusCode, wait, low);
        }

        return new FigmaException((int)response.StatusCode switch
        {
            401 => "Figma refused the token: it has expired or been revoked.",
            403 => $"Figma says this account can't open that file. Share the file with it in Figma. {detail}".TrimEnd(),
            404 => "Figma has no file at that address, or this account can't see it.",
            _ => $"Figma answered {(int)response.StatusCode}. {detail}".TrimEnd(),
        }, response.StatusCode);
    }

    private static string Message(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is { } json && (json["err"] ?? json["message"]) is JsonValue v && v.ToString() is { Length: > 0 } message)
            {
                return message.Length > 200 ? message[..200] + "…" : message;
            }
        }
        catch (System.Text.Json.JsonException)
        {
        }

        return "";
    }

    private static DateTime? Date(JsonNode? value) =>
        value is JsonValue v && DateTime.TryParse(v.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? d
            : null;

    private static string E(string value) => Uri.EscapeDataString(value);

    [GeneratedRegex("^[A-Za-z0-9]{10,64}$")]
    private static partial Regex BareKey();

    [GeneratedRegex("^/(?:design|file|proto|board|slides|deck)/([A-Za-z0-9]{10,64})(?:/|$)")]
    private static partial Regex FileUrlPath();

    [GeneratedRegex(@"^I?\d+:\d+(?:;\d+:\d+)*$")]
    private static partial Regex NodeIdPattern();
}
