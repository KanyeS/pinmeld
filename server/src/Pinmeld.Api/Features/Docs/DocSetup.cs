using Microsoft.AspNetCore.SignalR;
using Pinmeld.Api.Features.Presence;
using Pinmeld.Api.Features.Storage;

namespace Pinmeld.Api.Features.Docs;

internal static class DocSetup
{
    public static IServiceCollection AddPinmeldDocs(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSignalR().AddHubOptions<DocsHub>(o =>
        {
            // Snapshots carry a whole doc (bytes are sent as base64 in JSON).
            o.MaximumReceiveMessageSize = 3 * 1024 * 1024;
            o.AddFilter<PresenceRateFilter>();
        });
        services.AddSingleton<DocsRegistry>();
        services.AddSingleton<ILiveConnections, DocsConnections>();
        services.Configure<DocsOptions>(configuration.GetSection(DocsOptions.SectionName));
        services.AddSingleton<DocEditBuffer>();
        services.AddHostedService(sp => sp.GetRequiredService<DocEditBuffer>());
        services.AddScoped<DocIndexer>();
        services.AddScoped<DocSnapshots>();
        services.AddScoped<DocCreator>();
        services.AddSingleton<DocActivity>();
        services.AddHostedService<DocHistoryThinning>();
        services.AddSingleton<IBoardPictures, BoardPictures>();
        return services;
    }
}
