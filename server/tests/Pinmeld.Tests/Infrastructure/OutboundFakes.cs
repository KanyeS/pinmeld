using System.Collections.Concurrent;
using System.Net;
using Pinmeld.Api.Features.Notifications;

namespace Pinmeld.Tests.Infrastructure;

/// <summary>Records emails instead of sending them.</summary>
public sealed class RecordingEmailSender : IEmailSender
{
    public ConcurrentQueue<(string To, string Subject, string Text)> Sent { get; } = new();

    public bool IsConfigured => true;

    public Task SendAsync(string recipient, string subject, string text, CancellationToken ct)
    {
        Sent.Enqueue((recipient, subject, text));
        return Task.CompletedTask;
    }
}

/// <summary>Stands in for Slack, webhooks and issue trackers: records requests, and answers what tests set up (200 by default).</summary>
public sealed class FakeOutboundHandler : HttpMessageHandler
{
    public ConcurrentQueue<(HttpRequestMessage Request, string Body)> Requests { get; } = new();

    /// <summary>Answers for addresses starting with a prefix; the newest matching prefix wins.</summary>
    public ConcurrentDictionary<string, Func<HttpRequestMessage, string, HttpResponseMessage>> Responders { get; } = new();

    public IEnumerable<(HttpRequestMessage Request, string Body)> To(string urlPrefix) =>
        Requests.Where(r => r.Request.RequestUri!.ToString().StartsWith(urlPrefix, StringComparison.Ordinal));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Enqueue((request, body));
        var url = request.RequestUri!.ToString();
        var responder = Responders.Where(r => url.StartsWith(r.Key, StringComparison.Ordinal)).OrderByDescending(r => r.Key.Length).Select(r => r.Value).FirstOrDefault();
        return responder?.Invoke(request, body) ?? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") };
    }
}

/// <summary>Stands in for the IP database: 203.0.113.7 is on NordVPN, 198.51.100.4 on Telstra; anything else unknown.</summary>
internal sealed class FakeNetworkLookup : Pinmeld.Api.Features.Annotations.INetworkLookup
{
    public Pinmeld.Api.Features.Annotations.NetworkInfo? Find(IPAddress address) => address.ToString() switch
    {
        "203.0.113.7" => new("NordVPN S.A.", "Netherlands", "vpn"),
        "198.51.100.4" => new("Telstra Limited", "Australia", ""),
        _ => null,
    };
}

/// <summary>
/// Stands in for the diagram check: a diagram with a line saying BROKEN can't be drawn (on that line). Records what it
/// was asked.
/// </summary>
public sealed class FakeDiagramService : Pinmeld.Api.Features.Diagrams.IDiagramService
{
    public bool IsAvailable { get; set; } = true;

    public ConcurrentQueue<string> Checked { get; } = new();

    public Task<IReadOnlyList<Pinmeld.Api.Features.Diagrams.DiagramProblem?>> CheckAsync(IReadOnlyList<string> sources, CancellationToken ct)
    {
        foreach (var s in sources)
        {
            Checked.Enqueue(s);
        }

        return Task.FromResult<IReadOnlyList<Pinmeld.Api.Features.Diagrams.DiagramProblem?>>([.. sources.Select(Problem)]);
    }

    private static Pinmeld.Api.Features.Diagrams.DiagramProblem? Problem(string source)
    {
        var lines = source.Split('\n');
        var at = Array.FindIndex(lines, l => l.Contains("BROKEN", StringComparison.Ordinal));
        return at < 0 ? null : new(at + 1, "didn't expect \"BROKEN\" here", "Parse error");
    }
}

/// <summary>Stands in for Google Web Risk: hosts in <see cref="Dangerous"/> are on its lists.</summary>
public sealed class FakeSiteThreatLookup : Pinmeld.Api.Features.Sites.ISiteThreatLookup
{
    public System.Collections.Concurrent.ConcurrentDictionary<string, string> Dangerous { get; } = new(StringComparer.Ordinal);

    public bool Configured { get; set; } = true;

    public Task<IReadOnlyList<(string Host, string Threat)>> SearchAsync(IReadOnlyList<string> hosts, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<(string Host, string Threat)>>([.. hosts.Where(Dangerous.ContainsKey).Select(h => (h, Dangerous[h]))]);
}

/// <summary>Stands in for PageSpeed Insights: answers <see cref="Result"/>, or fails with <see cref="Failure"/>.</summary>
public sealed class FakePageSpeedClient : Pinmeld.Api.Features.SiteMaps.IPageSpeedClient
{
    public Pinmeld.Api.Features.SiteMaps.PageSpeedResult Result { get; set; } = new(
        new(91, 87, 100, 92), new(1800, 0.02, 120, 900, 1500), null);

    public string? Failure { get; set; }

    public System.Collections.Concurrent.ConcurrentQueue<(string Url, string Strategy)> Calls { get; } = new();

    public Task<Pinmeld.Api.Features.SiteMaps.PageSpeedResult> AuditAsync(string url, string strategy, CancellationToken ct)
    {
        Calls.Enqueue((url, strategy));
        return Failure is { } failure ? throw new Pinmeld.Api.Features.SiteMaps.PageSpeedException(failure) : Task.FromResult(Result);
    }
}
