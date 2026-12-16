using Pinmeld.Api.Features.DataSources.Adapters;
using Pinmeld.Api.Features.DataSources.Adapters.Sql;

namespace Pinmeld.Api.Features.DataSources;

internal static class DataSourceSetup
{
    public static IServiceCollection AddPinmeldDataSources(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<DataSourceOptions>(configuration.GetSection(DataSourceOptions.SectionName));
        services.AddSingleton<DataSourceSecrets>();
        services.AddSingleton<IDataSourceAdapter, PrometheusAdapter>();
        services.AddSingleton<IDataSourceAdapter, GitHubAdapter>();
        services.AddSingleton<IDataSourceAdapter, GrafanaAdapter>();
        services.AddSingleton<IDataSourceAdapter, GoogleAdapter>();
        services.AddSingleton<IDataSourceAdapter, PowerBiAdapter>();
        services.AddSingleton<IDataSourceAdapter, PostHogAdapter>();
        services.AddSingleton<IDataSourceAdapter, PlausibleAdapter>();
        services.AddSingleton<IDataSourceAdapter, ChurnZeroAdapter>();
        services.AddSingleton<IDataSourceAdapter, UmamiAdapter>();
        services.AddSingleton<IDataSourceAdapter, HttpJsonAdapter>();
        services.AddSingleton<IDataSourceAdapter, CruxAdapter>();
        services.AddSingleton<IDataSourceAdapter, SentryAdapter>();
        services.AddSingleton<IDataSourceAdapter, PostgresAdapter>();
        services.AddSingleton<IDataSourceAdapter, MySqlAdapter>();
        services.AddSingleton<IDataSourceAdapter, SqlServerAdapter>();
        services.AddSingleton<IDataSourceAdapter, SampleAdapter>();
        services.AddSingleton<MetricQueryService>();
        services.AddScoped<Schema.SchemaMaps>();
        services.AddSingleton<Schema.SchemaRefresher>();
        services.AddHostedService(sp => sp.GetRequiredService<Schema.SchemaRefresher>());
        MetricQueryService.AddHttpClient(services);
        return services;
    }
}
