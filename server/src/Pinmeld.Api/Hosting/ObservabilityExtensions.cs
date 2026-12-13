using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Formatting.Compact;

namespace Pinmeld.Api.Hosting;

internal static class ObservabilityExtensions
{
    public const string ServiceName = "pinmeld-server";

    /// <summary>
    /// Sets up Serilog: readable console output in Development, compact JSON everywhere else.
    /// Also sets up OpenTelemetry traces and metrics. They are only exported when
    /// <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set, or (metrics only) for a Prometheus to scrape when
    /// <c>Pinmeld:Metrics:Prometheus</c> is on (see <see cref="MetricsOptions"/>), so a plain install sends nothing.
    /// </summary>
    public static WebApplicationBuilder AddPinmeldObservability(this WebApplicationBuilder builder)
    {
        var isDevelopment = builder.Environment.IsDevelopment();

        builder.Services.AddSerilog((services, logger) =>
        {
            logger.ReadFrom.Configuration(builder.Configuration)
                .ReadFrom.Services(services)
                .Enrich.FromLogContext();

            if (isDevelopment)
            {
                logger.WriteTo.Console(formatProvider: System.Globalization.CultureInfo.InvariantCulture);
            }
            else
            {
                logger.WriteTo.Console(new RenderedCompactJsonFormatter());
            }
        });

        builder.Services.Configure<MetricsOptions>(builder.Configuration.GetSection(MetricsOptions.SectionName));
        builder.Services.AddSingleton<PinmeldMetrics>();

        // Traces and metrics are only collected when there's somewhere to send them: collecting them for nobody costs
        // CPU on every request. OTLP takes both; a Prometheus scrape takes metrics only.
        var otlp = !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
        var prometheus = builder.Configuration.GetSection(MetricsOptions.SectionName).Get<MetricsOptions>() is { Prometheus: true } metrics ? metrics : null;
        if (otlp || prometheus is not null)
        {
            var telemetry = builder.Services.AddOpenTelemetry()
                .ConfigureResource(r => r.AddService(ServiceName, serviceVersion: AppVersion.Current))
                .WithMetrics(m =>
                {
                    m.AddAspNetCoreInstrumentation()
                        .AddHttpClientInstrumentation()
                        .AddMeter("System.Runtime")
                        .AddMeter(PinmeldMetrics.MeterName);
                    if (otlp)
                    {
                        m.AddOtlpExporter();
                    }

                    if (prometheus is not null)
                    {
                        m.AddPrometheusHttpListener(o =>
                        {
                            // Every interface ("*") isn't a host name the exporter takes: it's set on the listener itself.
                            var everywhere = prometheus.Host is "*" or "+";
                            o.Host = everywhere ? "localhost" : prometheus.Host;
                            o.Port = prometheus.Port;
                            if (everywhere)
                            {
                                o.ConfigureHttpListener = (_, listener) =>
                                {
                                    listener.Prefixes.Clear();
                                    listener.Prefixes.Add($"http://*:{prometheus.Port}/");
                                };
                            }
                        });
                    }
                });
            if (otlp)
            {
                telemetry.WithTracing(t => t
                    .AddAspNetCoreInstrumentation(o => o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health", StringComparison.Ordinal))
                    .AddHttpClientInstrumentation()
                    .AddOtlpExporter());
            }
        }

        return builder;
    }
}
