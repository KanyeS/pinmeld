using Pinmeld.Api.Features.Docs;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.SiteMaps;

/// <summary>Site maps as docs.</summary>
internal sealed class SiteMapKind(PinmeldDbContext db) : IDocKind
{
    public string Kind => DocKinds.SiteMap;

    public Task StartAsync(Doc doc, CreateDocRequest request, CancellationToken ct)
    {
        doc.Content = Summary(null);
        db.SiteMaps.Add(new SiteMap { DocId = doc.Id, OrganizationId = doc.OrganizationId });
        return Task.CompletedTask;
    }

    /// <summary>The doc's text: what it maps and what the latest run found.</summary>
    internal static string Summary(SiteMapRun? run, int routes = 0) =>
        run is null
            ? "Site map: nothing mapped yet. Open the site, then choose Map this site in the Pinmeld extension.\n"
            : $"Site map of [{run.StartUrl}]({run.StartUrl})\n\n{run.PageCount} pages, {routes} routes · mapped {run.StartedAt:yyyy-MM-dd}\n";
}
