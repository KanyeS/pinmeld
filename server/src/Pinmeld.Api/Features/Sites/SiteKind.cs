using Pinmeld.Api.Features.Docs;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Sites;

/// <summary>Hosted sites as docs: a new one gets its address.</summary>
internal sealed class SiteKind(PinmeldDbContext db) : IDocKind
{
    public string Kind => DocKinds.Site;

    public Task StartAsync(Doc doc, CreateDocRequest request, CancellationToken ct)
    {
        var site = new HostedSite { DocId = doc.Id, OrganizationId = doc.OrganizationId, Slug = HostedSite.NewSlug() };
        doc.Content = Summary(site, null);
        db.HostedSites.Add(site);
        return Task.CompletedTask;
    }

    /// <summary>What search, links and assistants see of a site: where it is, what it is and which version is live.</summary>
    internal static string Summary(HostedSite site, SiteVersion? version) =>
        $"Hosted site: [{HostedSite.PathOf(site.Slug)}]({HostedSite.PathOf(site.Slug)})\n\n"
        + (site.Description.Length > 0 ? site.Description + "\n\n" : "")
        + (version is null ? "Nothing uploaded yet.\n" : $"Version {version.Number} · {version.FileCount} files · uploaded {version.CreatedAt:yyyy-MM-dd}\n");
}
