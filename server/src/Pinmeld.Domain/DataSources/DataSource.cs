namespace Pinmeld.Domain.DataSources;

public static class DataSourceKinds
{
    /// <summary>A Prometheus server, queried with PromQL.</summary>
    public const string Prometheus = "prometheus";

    /// <summary>A Grafana server: queries any of its data sources through it, and imports its dashboards as boards.</summary>
    public const string Grafana = "grafana";

    /// <summary>Google Analytics 4 and Search Console, through one Google service account.</summary>
    public const string Google = "google";

    /// <summary>A Power BI semantic model, queried with DAX as an Entra app.</summary>
    public const string PowerBi = "powerbi";

    /// <summary>A PostHog project: trends, or HogQL that Admins write.</summary>
    public const string PostHog = "posthog";

    /// <summary>A Plausible site, through its Stats API.</summary>
    public const string Plausible = "plausible";

    /// <summary>An Umami website.</summary>
    public const string Umami = "umami";

    /// <summary>Any API that answers with JSON, rows read from where they are in the answer.</summary>
    public const string HttpJson = "http-json";

    /// <summary>A PostgreSQL database, read-only.</summary>
    public const string Postgres = "postgres";

    /// <summary>A MySQL or MariaDB database, read-only.</summary>
    public const string MySql = "mysql";

    /// <summary>A SQL Server or Azure SQL database, read-only.</summary>
    public const string SqlServer = "sqlserver";

    /// <summary>Real Chrome visitors' Core Web Vitals, week by week, from the Chrome UX Report.</summary>
    public const string Crux = "crux";

    /// <summary>A Sentry organisation's errors and transactions.</summary>
    public const string Sentry = "sentry";

    /// <summary>A ChurnZero account's customers, contacts and events, through its REST API (OData).</summary>
    public const string ChurnZero = "churnzero";

    /// <summary>A GitHub repository's releases or deployments: marks on charts.</summary>
    public const string GitHub = "github";

    /// <summary>Built-in sample data: needs no connection; what a demo server offers.</summary>
    public const string Sample = "sample";
}

/// <summary>
/// A connection an organisation's Admins set up once (a Prometheus server, a Google Analytics property, a Power BI dataset,
/// a database...) and share with chosen doc spaces, whose people then chart it in docs and on boards. Pinmeld queries it on
/// their behalf: the secrets never leave the server.
/// </summary>
public sealed class DataSource
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid OrganizationId { get; init; }

    /// <summary>One of <see cref="DataSourceKinds"/>.</summary>
    public required string Kind { get; init; }

    public required string Name { get; set; }

    /// <summary>The settings that aren't secret (an address, a property id...), as JSON in the kind's own shape.</summary>
    public string SettingsJson { get; set; } = "{}";

    /// <summary>The secrets (passwords, tokens, keys), a JSON object of strings encrypted with the server's keys. Null when there are none.</summary>
    public string? ProtectedSecrets { get; set; }

    public Guid CreatedByUserId { get; init; }

    public DateTime CreatedAt { get; init; }

    public DateTime? LastSuccessAt { get; set; }

    public DateTime? LastErrorAt { get; set; }

    public string? LastError { get; set; }
}

/// <summary>A doc space a data source is shared with: the organisation's General space (<see cref="ProjectId"/> null) or a product.</summary>
public sealed class DataSourceShare
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid DataSourceId { get; init; }

    public Guid? ProjectId { get; init; }
}

/// <summary>
/// A saved query on a data source ("Signups", "p95 latency"), with how to show it. It lives in a doc space, like docs and
/// boards: its people can chart it in that space's docs and boards.
/// </summary>
public sealed class Metric
{
    public const int MaxNameLength = 100;

    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid OrganizationId { get; init; }

    /// <summary>The product whose space it's in, or null for the organisation's General space.</summary>
    public Guid? ProjectId { get; init; }

    public required Guid DataSourceId { get; init; }

    public required string Name { get; set; }

    public string? Description { get; set; }

    /// <summary>The query, as JSON in the data source kind's own shape (e.g. <c>{"promql":"..."}</c>).</summary>
    public required string QueryJson { get; set; }

    /// <summary>How it's drawn (chart kind, unit...), as JSON the apps read.</summary>
    public string ViewJson { get; set; } = "{}";

    /// <summary>The time range it shows unless a board or doc says otherwise, e.g. <c>7d</c>.</summary>
    public string DefaultRange { get; set; } = "7d";

    public Guid CreatedByUserId { get; init; }

    public DateTime CreatedAt { get; init; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// A metric's result frozen at one moment, so a doc can show what the numbers were then. Never changes, and outlives its
/// metric and data source: it keeps their name and look.
/// </summary>
public sealed class MetricSnapshot
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid OrganizationId { get; init; }

    public Guid? ProjectId { get; init; }

    /// <summary>The metric it was taken from, until that's deleted.</summary>
    public Guid? MetricId { get; set; }

    public required string Name { get; init; }

    public string ViewJson { get; init; } = "{}";

    public required DateTime From { get; init; }

    public required DateTime To { get; init; }

    /// <summary>The result as the apps read it (columns and rows).</summary>
    public required string ResultJson { get; init; }

    public Guid TakenByUserId { get; init; }

    public DateTime TakenAt { get; init; }
}
