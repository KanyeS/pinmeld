using Pinmeld.Api.Features.Annotations;
using Pinmeld.Api.Features.Media;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Issues;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Issues;

/// <summary>
/// The files captured with a comment (its screenshot, full-page screenshot, video), put in the issue made from it: uploaded
/// to trackers that take files, so they keep and serve them; for GitHub, which can't, shown from Pinmeld's public address.
/// </summary>
internal sealed partial class IssueService
{
    /// <summary>
    /// A comment's file, and where it's kept here (for its public address). A recording's <see cref="Poster"/> is its still,
    /// shown where the tracker can't play the video.
    /// </summary>
    private sealed record CommentFile(IssueFile File, AnnotationScreenshot? Screenshot, AnnotationMedia? Media, CommentFile? Poster = null);

    private async Task<List<CommentFile>> FilesAsync(Annotation comment, CancellationToken ct)
    {
        var files = new List<CommentFile>();
        if (await db.AnnotationScreenshots.SingleOrDefaultAsync(s => s.AnnotationId == comment.Id, ct) is { } screenshot)
        {
            var bytes = screenshot.Bytes;
            files.Add(new CommentFile(
                new IssueFile("Screenshot", $"screenshot.{PublicMediaEndpoints.Extension(screenshot.ContentType)}", screenshot.ContentType, bytes.Length,
                    _ => Task.FromResult<Stream>(new MemoryStream(bytes, writable: false))),
                screenshot, null));
        }

        var stored = await db.AnnotationMedia.Where(m => m.AnnotationId == comment.Id).OrderBy(m => m.Kind).ToListAsync(ct);
        CommentFile? poster = null;
        if (stored.Find(m => m.Kind == MediaKinds.Thumbnail) is { } still)
        {
            poster = new CommentFile(new IssueFile("Recording", $"recording.{PublicMediaEndpoints.Extension(still.ContentType)}", still.ContentType, still.Size, Opener(still)), null, still);
        }

        foreach (var media in stored.Where(m => m.Kind != MediaKinds.Thumbnail))
        {
            var (label, name) = media.Kind == MediaKinds.Video ? ("Recording", "recording") : ("Full page", "full-page");
            files.Add(new CommentFile(
                new IssueFile(label, $"{name}.{PublicMediaEndpoints.Extension(media.ContentType)}", media.ContentType, media.Size, Opener(media)), null, media,
                media.Kind == MediaKinds.Video ? poster : null));
        }

        return files;
    }

    /// <summary>Opens a stored file when it's sent. Missing from the store (deleted meanwhile): the upload fails, and the file is shown from Pinmeld instead.</summary>
    private Func<CancellationToken, Task<Stream>> Opener(AnnotationMedia media) => async ct =>
        (await mediaStore.GetAsync(media.StorageKey, null, null, ct))?.Content
            ?? throw new InvalidOperationException($"The {media.Kind} file is missing from storage.");

    /// <summary>
    /// The files left out of the issue because Pinmeld's address is local (see <see cref="IsLocalAddress"/>): the tracker
    /// would only show a broken picture. Said to the person who made the issue.
    /// </summary>
    public IReadOnlyCollection<string> LeftOut => leftOut;

    private readonly SortedSet<string> leftOut = new(StringComparer.Ordinal);

    /// <summary>
    /// What to tell the person about files left out of an issue: Pinmeld is at a local address the tracker can't load
    /// pictures from. Null when nothing was left out.
    /// </summary>
    public string? LeftOutNotice(string kind)
    {
        if (leftOut.Count == 0)
        {
            return null;
        }

        var what = string.Join(" and ", leftOut.Select(l => l.ToLowerInvariant()));
        var host = Uri.TryCreate(Origin(), UriKind.Absolute, out var u) ? u.Authority : "a local address";
        return $"The {what} {(leftOut.Count == 1 ? "wasn't" : "weren't")} added to the {TrackerKinds.Name(kind)} issue: this Pinmeld is at {host}, "
            + $"which {TrackerKinds.Name(kind)} can't load pictures from. That works once Pinmeld runs at a public address.";
    }

    /// <summary>
    /// Whether an address can only be reached from this machine or network (localhost, a private or link-local IP, a name
    /// without a dot, .local, .lan, .internal, .home.arpa), so a tracker's servers can't fetch anything from it.
    /// </summary>
    internal static bool IsLocalAddress(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var host = uri.IdnHost.TrimEnd('.');
        if (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var ip))
        {
            if (System.Net.IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal)
            {
                return true;
            }

            if (ip.IsIPv4MappedToIPv6)
            {
                ip = ip.MapToIPv4();
            }

            var b = ip.GetAddressBytes();
            return b.Length == 4 && (b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and <= 127) || b[0] == 0);
        }

        return !host.Contains('.', StringComparison.Ordinal)
            || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || LocalSuffixes.Any(t => host.EndsWith(t, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Names only a local network resolves.</summary>
    private static readonly string[] LocalSuffixes = [".localhost", ".local", ".lan", ".internal", ".home.arpa"];

    /// <summary>
    /// The file at Pinmeld's public address (made the first time it's needed); null without an address to give, or when
    /// the address is local and the tracker couldn't load it (noted in <see cref="LeftOut"/>).
    /// </summary>
    private async Task<string?> PublicUrlAsync(CommentFile file, CancellationToken ct)
    {
        var origin = Origin();
        if (origin.Length == 0)
        {
            return null;
        }

        if (IsLocalAddress(origin))
        {
            leftOut.Add(file.File.Label);
            return null;
        }

        string token;
        if (file.Screenshot is { } screenshot)
        {
            token = screenshot.PublicToken ??= PublicMediaEndpoints.NewToken();
        }
        else
        {
            token = file.Media!.PublicToken ??= PublicMediaEndpoints.NewToken();
        }

        await db.SaveChangesAsync(ct);
        return $"{origin}{PublicMediaEndpoints.PathPrefix}/{token}.{PublicMediaEndpoints.Extension(file.File.ContentType)}";
    }

    /// <summary>
    /// The lines that show the comment's files in an issue or note, and those to attach once it exists. Trackers that take
    /// files upfront get them uploaded now; if that fails, or the tracker takes none, they're shown from the public address.
    /// </summary>
    private async Task<(List<string> Lines, List<IssueFile> Later)> PlaceFilesAsync(
        IssueTrackerConnection connection, IIssueTracker tracker, TrackerSettings settings, TrackerToken token, Annotation comment, CancellationToken ct)
    {
        var lines = new List<string>();
        var later = new List<IssueFile>();
        foreach (var file in await FilesAsync(comment, ct))
        {
            // A recording where the tracker can't play it (all but GitLab): its still, opening where it plays.
            if (file.Poster is { } poster && connection.Kind != TrackerKinds.GitLab)
            {
                lines.AddRange(await RecordingLinesAsync(connection, tracker, settings, token, comment, file, poster, later, ct));
                continue;
            }

            if (tracker is IIssueFiles { Upfront: false })
            {
                lines.Add($"**{file.File.Label}:** attached ({file.File.FileName})");
                later.Add(file.File);
                continue;
            }

            string? shown = null;
            if (tracker is IIssueFiles uploads)
            {
                try
                {
                    shown = await accounts.WithAsync(token, t => uploads.UploadAsync(settings, t, null, file.File, ct), ct);
                }
                catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
                {
                    connection.LastError = Clip($"Uploading the {file.File.Label.ToLowerInvariant()}: {ex.Message}");
                    connection.LastErrorAt = clock.GetUtcNow().UtcDateTime;
                }
            }

            if (shown is null && await PublicUrlAsync(file, ct) is { } url)
            {
                shown = file.File.Markdown(url);
            }

            if (shown is not null)
            {
                lines.Add($"**{file.File.Label}:**");
                lines.Add(shown);
            }
        }

        return (lines, later);
    }

    /// <summary>
    /// A recording shown by its still, which opens where it plays: Pinmeld's page for the comment (people sign in to it),
    /// or on GitHub, the recording's public address. The video itself still goes to the tracker where it takes files.
    /// </summary>
    private async Task<List<string>> RecordingLinesAsync(
        IssueTrackerConnection connection, IIssueTracker tracker, TrackerSettings settings, TrackerToken token, Annotation comment,
        CommentFile video, CommentFile poster, List<IssueFile> later, CancellationToken ct)
    {
        var lines = new List<string> { $"**{video.File.Label}:**" };
        var play = connection.Kind == TrackerKinds.GitHub
            ? await PublicUrlAsync(video, ct)
            : Origin() is { Length: > 0 } origin ? $"{origin}/comments/{comment.Id}" : null;

        if (tracker is IIssueFiles { Upfront: true } uploads)
        {
            string? still = null, file = null;
            try
            {
                still = await accounts.WithAsync(token, t => uploads.UploadAsync(settings, t, null, poster.File, ct), ct);
                file = await accounts.WithAsync(token, t => uploads.UploadAsync(settings, t, null, video.File, ct), ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
            {
                connection.LastError = Clip($"Uploading the recording: {ex.Message}");
                connection.LastErrorAt = clock.GetUtcNow().UtcDateTime;
            }

            still ??= await PublicUrlAsync(poster, ct) is { } stillUrl ? poster.File.Markdown(stillUrl) : null;
            AddPlayable(lines, still, play);
            if (file is not null)
            {
                lines.Add(file.Replace($"[{video.File.Label}]", "[Download the recording]", StringComparison.Ordinal));
            }

            return lines;
        }

        if (tracker is IIssueFiles { Upfront: false })
        {
            // Jira and Forgejo: the video and its still attached; the still shown from here, opening where it plays.
            later.Add(video.File);
            lines[0] = $"**{video.File.Label}:** attached ({video.File.FileName})";
            if (connection.Kind == TrackerKinds.Jira)
            {
                if (play is not null)
                {
                    lines.Add($"Play it here: {play}");
                }

                return lines;
            }
        }

        AddPlayable(lines, await PublicUrlAsync(poster, ct) is { } url ? poster.File.Markdown(url) : null, play);
        // Nothing to show or play (Pinmeld's address is local): no heading on its own either.
        return lines.Count > 1 ? lines : [];
    }

    /// <summary>
    /// The still, linked to where the recording plays, and a link saying so: some trackers (Azure DevOps) open a picture
    /// in their own viewer when it's clicked, whatever it links to. Or just the link, without a still.
    /// </summary>
    private static void AddPlayable(List<string> lines, string? still, string? play)
    {
        if (still is not null && play is not null)
        {
            lines.Add($"[{still}]({play})");
            lines.Add($"[▶ Play the recording]({play})");
        }
        else if (play is not null)
        {
            lines.Add($"[Play the recording]({play})");
        }
        else if (still is not null)
        {
            lines.Add(still);
        }
    }

    /// <summary>Attaches files to the issue now it exists (Jira, Forgejo). Failures are noted on the connection; the issue stands.</summary>
    private async Task AttachLaterAsync(
        IssueTrackerConnection connection, IIssueTracker tracker, TrackerSettings settings, TrackerToken token, string issueExternalId, string key,
        List<IssueFile> later, CancellationToken ct)
    {
        if (later.Count == 0 || tracker is not IIssueFiles uploads)
        {
            return;
        }

        foreach (var file in later)
        {
            try
            {
                await accounts.WithAsync(token, t => uploads.UploadAsync(settings, t, issueExternalId, file, ct), ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
            {
                connection.LastError = Clip($"Attaching the {file.Label.ToLowerInvariant()} to {key}: {ex.Message}");
                connection.LastErrorAt = clock.GetUtcNow().UtcDateTime;
            }
        }

        await db.SaveChangesAsync(ct);
    }
}
