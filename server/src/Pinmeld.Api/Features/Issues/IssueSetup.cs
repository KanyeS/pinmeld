namespace Pinmeld.Api.Features.Issues;

internal static class IssueSetup
{
    public static IServiceCollection AddPinmeldIssues(this IServiceCollection services)
    {
        services.AddSingleton<Trackers>();
        services.AddScoped<IssueService>();
        services.AddScoped<TrackerAccounts>();
        services.AddScoped<TrackerPlaces>();
        services.AddSingleton<TrackerOAuthApps>();
        services.AddHostedService(sp => sp.GetRequiredService<TrackerOAuthApps>());
        services.AddSingleton<TrackerOAuth>();
        services.AddOptions<TrackerOAuthOptions>().BindConfiguration(TrackerOAuthOptions.SectionName);
        services.AddSingleton<IssueSyncService>();
        services.AddHostedService(sp => sp.GetRequiredService<IssueSyncService>());
        return services;
    }
}
