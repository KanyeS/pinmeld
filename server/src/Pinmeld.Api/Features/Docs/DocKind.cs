using Pinmeld.Domain.Docs;

namespace Pinmeld.Api.Features.Docs;

/// <summary>
/// What a kind of doc needs besides being a doc. The feature a kind belongs to (kanbans, hosted sites, site maps) registers one,
/// so docs don't depend on the features built on them. Plain docs and boards need none.
/// </summary>
internal interface IDocKind
{
    /// <summary>One of <see cref="DocKinds"/>.</summary>
    string Kind { get; }

    /// <summary>A new doc of the kind, about to be saved: gives it its first contents, and adds what the kind keeps about it.</summary>
    Task StartAsync(Doc doc, CreateDocRequest request, CancellationToken ct);

    /// <summary>The doc changed, and <paramref name="state"/> is its new Yjs state: updates what's kept about it. Called before the change is committed.</summary>
    /// <returns>What to do once it's saved, such as telling people, given who made the change; null for nothing.</returns>
    Task<Func<Guid, CancellationToken, Task>?> ChangedAsync(Doc doc, byte[] state, DateTime now, CancellationToken ct) =>
        Task.FromResult<Func<Guid, CancellationToken, Task>?>(null);
}
