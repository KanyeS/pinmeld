using System.Net;
using System.Text;
using System.Text.Json;
using Pinmeld.Api.Features.DataSources;
using Pinmeld.Api.Features.DataSources.Adapters;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

/// <summary>Power BI: DAX through executeQueries as an Entra app; builder queries for everyone, hand-written DAX for Admins.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class PowerBiTests(PinmeldApiFactory factory)
{
    private const string Api = "https://api.powerbi.com/v1.0/myorg/groups/";

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed record Model(string Tenant, Guid Workspace, Guid Dataset)
    {
        public string Queries => $"{Api}{Workspace}/datasets/{Dataset}/executeQueries";
    }

    /// <summary>A tenant that signs the app in, and a model answering DAX with <paramref name="answer"/>.</summary>
    private Model Fake(Func<string, HttpResponseMessage> answer)
    {
        var model = new Model($"t{Guid.NewGuid():N}.onmicrosoft.com", Guid.NewGuid(), Guid.NewGuid());
        factory.Outbound.Responders[$"https://login.microsoftonline.com/{model.Tenant}/oauth2/v2.0/token"] = (_, body) =>
            body.Contains("client_secret=s3cret", StringComparison.Ordinal) && body.Contains("grant_type=client_credentials", StringComparison.Ordinal)
                ? Json("""{"token_type":"Bearer","expires_in":3599,"access_token":"eyJ.pbi"}""")
                : Json("""{"error":"invalid_client","error_description":"AADSTS7000215: Invalid client secret provided.\r\nTrace ID: 1"}""", HttpStatusCode.Unauthorized);
        factory.Outbound.Responders[$"{Api}{model.Workspace}/datasets/{model.Dataset}"] = (_, _) => Json("""{"id":"x","name":"Sales"}""");
        factory.Outbound.Responders[model.Queries] = (_, body) =>
        {
            using var request = JsonDocument.Parse(body);
            return answer(request.RootElement.GetProperty("queries")[0].GetProperty("query").GetString()!);
        };
        return model;
    }

    private static string Rows(string rows) => $$"""{"results":[{"tables":[{"rows":{{rows}}}]}]}""";

    private static async Task<(HttpClient Admin, Guid OrgId, Guid ProjectId, HttpClient Commenter)> OrgAsync(PinmeldApiFactory factory)
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var project = await Scenario.CreateProjectAsync(admin, org.Id);
        var (commenter, _) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Commenter");
        return (admin, org.Id, project.Id, commenter);
    }

    private static async Task<DataSourceDto> ConnectAsync(HttpClient admin, Guid orgId, Guid projectId, Model model, string secret = "s3cret")
    {
        using var response = await admin.PostJsonAsync($"/api/orgs/{orgId}/data-sources", new
        {
            kind = "powerbi", name = "Sales model",
            settings = new { tenantId = model.Tenant, clientId = Guid.NewGuid().ToString(), workspaceId = model.Workspace.ToString(), datasetId = model.Dataset.ToString() },
            secrets = new { clientSecret = secret }, spaces = new { general = false, projectIds = new[] { projectId } },
        });
        return await response.ReadAsync<DataSourceDto>(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Settings_are_checked_and_a_wrong_secret_says_what_Microsoft_said()
    {
        var model = Fake(_ => Json(Rows("""[{"[ok]":1}]""")));
        var (admin, orgId, projectId, commenter) = await OrgAsync(factory);
        using var _ = admin;
        using var __ = commenter;
        using (var bad = await admin.PostJsonAsync($"/api/orgs/{orgId}/data-sources", new
        {
            kind = "powerbi", name = "Sales", settings = new { tenantId = "not a tenant", clientId = "x", workspaceId = Guid.NewGuid().ToString(), datasetId = "y" },
            secrets = new { clientSecret = "s" }, spaces = new { general = true, projectIds = Array.Empty<Guid>() },
        }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            var body = await bad.Content.ReadAsStringAsync();
            Assert.Contains("tenantId", body, StringComparison.Ordinal);
            Assert.Contains("clientId", body, StringComparison.Ordinal);
            Assert.Contains("datasetId", body, StringComparison.Ordinal);
            Assert.DoesNotContain("workspaceId", body, StringComparison.Ordinal);
        }

        var wrong = await ConnectAsync(admin, orgId, projectId, model, secret: "wrong");
        using (var test = await admin.PostAsync(new Uri($"/api/orgs/{orgId}/data-sources/{wrong.Id}/test", UriKind.Relative), null))
        {
            var result = await test.ReadAsync<TestResultDto>();
            Assert.False(result.Ok);
            Assert.Equal("Microsoft refused the app: AADSTS7000215: Invalid client secret provided.", result.Error);
        }

        var right = await ConnectAsync(admin, orgId, projectId, model);
        using var ok = await admin.PostAsync(new Uri($"/api/orgs/{orgId}/data-sources/{right.Id}/test", UriKind.Relative), null);
        Assert.Equal(new TestResultDto(true, null), await ok.ReadAsync<TestResultDto>());
    }

    [Fact]
    public async Task Builder_charts_are_written_as_quoted_DAX_and_hand_written_DAX_is_for_Admins()
    {
        var model = Fake(dax => dax switch
        {
            _ when dax.Contains("INFO.VIEW.TABLES", StringComparison.Ordinal) => Json(Rows("""[{"[Name]":"Sales","[IsHidden]":false},{"[Name]":"Date","[IsHidden]":false},{"[Name]":"Secret","[IsHidden]":true}]""")),
            _ when dax.Contains("INFO.VIEW.COLUMNS", StringComparison.Ordinal) => Json(Rows("""[{"[Table]":"Date","[Name]":"Date","[DataType]":"DateTime","[IsHidden]":false},{"[Table]":"Sales","[Name]":"Region","[DataType]":"Text","[IsHidden]":false},{"[Table]":"Secret","[Name]":"Salary","[DataType]":"Int64","[IsHidden]":false}]""")),
            _ when dax.Contains("INFO.VIEW.MEASURES", StringComparison.Ordinal) => Json(Rows("""[{"[Table]":"Sales","[Name]":"Total Sales","[IsHidden]":false}]""")),
            _ when dax.Contains("INFO.VIEW.RELATIONSHIPS", StringComparison.Ordinal) => Json(Rows("""[{"[FromTable]":"Sales","[FromColumn]":"Day","[ToTable]":"Date","[ToColumn]":"Date","[FromCardinality]":"Many","[ToCardinality]":"One","[IsActive]":true,"[CrossFilteringBehavior]":"OneDirection"}]""")),
            _ when dax.StartsWith("EVALUATE\nSUMMARIZECOLUMNS", StringComparison.Ordinal) => Json(Rows("""
                [{"Date[Date]":"2024-03-01T00:00:00","Sales[Region]":"North","[m0]":120.5},
                 {"Date[Date]":"2024-03-01T00:00:00","Sales[Region]":"South","[m0]":null},
                 {"Date[Date]":"2024-03-02T00:00:00","Sales[Region]":"North","[m0]":80},
                 {"Date[Date]":"2024-03-02T00:00:00","Sales[Region]":"South","[m0]":300}]
                """)),
            _ => Json(Rows("""[{"Sales[Region]":"North","[Sum]":200.5,"[When]":"2024-03-01T00:00:00"}]""")),
        });
        var (admin, orgId, projectId, commenter) = await OrgAsync(factory);
        using var _ = admin;
        using var __ = commenter;
        var source = await ConnectAsync(admin, orgId, projectId, model);

        using (var catalog = await commenter.GetAsync(new Uri($"/api/orgs/{orgId}/data-sources/{source.Id}/catalog?projectId={projectId}", UriKind.Relative)))
        {
            var body = await catalog.Content.ReadAsStringAsync();
            Assert.Contains("\"Total Sales\"", body, StringComparison.Ordinal);
            Assert.Contains("\"column:date\"", body, StringComparison.Ordinal);
            Assert.DoesNotContain("Salary", body, StringComparison.Ordinal); // a hidden table's columns aren't offered
        }

        using var created = await commenter.PostJsonAsync($"/api/orgs/{orgId}/metrics", new
        {
            projectId, dataSourceId = source.Id, name = "Sales by region",
            query = new { measures = new[] { "Total Sales" }, date = new { table = "Date", column = "Date" }, breakdown = new { table = "Sales", column = "Region" }, over = "time" },
        });
        var metric = await created.ReadAsync<MetricDto>(HttpStatusCode.Created);
        using var query = await commenter.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { from = "2024-03-01T00:00:00Z", to = "2024-03-03T00:00:00Z" });
        var result = await query.ReadAsync<QueryResultDto>();
        Assert.Equal(["time", "South", "North"], result.Columns.Select(c => c.Name)); // biggest first
        Assert.Equal(new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), result.Rows[0][0].GetInt64());
        Assert.Equal(JsonValueKind.Null, result.Rows[0][1].ValueKind);
        Assert.Equal(120.5, result.Rows[0][2].GetDouble());

        var dax = Assert.Single(factory.Outbound.To(model.Queries), r => r.Body.Contains("SUMMARIZECOLUMNS", StringComparison.Ordinal)).Body;
        using (var sent = JsonDocument.Parse(dax))
        {
            var text = sent.RootElement.GetProperty("queries")[0].GetProperty("query").GetString()!;
            Assert.Contains("'Date'[Date] >= (DATE(2024, 3, 1) + TIME(0, 0, 0))", text, StringComparison.Ordinal);
            Assert.Contains("\"m0\", [Total Sales]", text, StringComparison.Ordinal);
            Assert.True(sent.RootElement.GetProperty("serializerSettings").GetProperty("includeNulls").GetBoolean());
        }

        // Names are quoted, so one can't close its brackets and add DAX of its own.
        var spec = PowerBiAdapter.Spec.From(JsonDocument.Parse("""{"measures":["x]) EVALUATE Secret //"],"over":"total","breakdown":{"table":"It's","column":"a]b"}}""").RootElement);
        var built = PowerBiAdapter.Build(spec, new TimeRange(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc), TimeSpan.FromDays(1)));
        Assert.Contains("[x]]) EVALUATE Secret //]", built, StringComparison.Ordinal);
        Assert.Contains("'It''s'[a]]b]", built, StringComparison.Ordinal);

        // Hand-written DAX reads anything in the model: Admins only. {{from}} becomes the range.
        var raw = new { dax = "EVALUATE FILTER(Sales, Sales[When] >= {{from}})" };
        await commenter.PostJsonAsync($"/api/orgs/{orgId}/metrics", new { projectId, dataSourceId = source.Id, name = "Raw", query = raw }).ExpectAsync(HttpStatusCode.Forbidden);
        using var preview = await admin.PostJsonAsync($"/api/orgs/{orgId}/metrics/preview", new { projectId, dataSourceId = source.Id, query = raw, from = "2024-03-01T00:00:00Z", to = "2024-03-02T00:00:00Z" });
        var table = await preview.ReadAsync<QueryResultDto>();
        Assert.Equal(["When", "Region", "Sum"], table.Columns.Select(c => c.Name)); // the time column first
        Assert.Equal(["Time", "Text", "Number"], table.Columns.Select(c => c.Type));
        Assert.Contains(factory.Outbound.To(model.Queries), r => Dax(r.Body).Contains("Sales[When] >= (DATE(2024, 3, 1) + TIME(0, 0, 0))", StringComparison.Ordinal));
    }

    private static string Dax(string body)
    {
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("queries")[0].GetProperty("query").GetString()!;
    }

    [Fact]
    public void Row_level_security_and_tenant_settings_are_explained()
    {
        using var rls = JsonDocument.Parse("""{"error":{"code":"DatasetExecuteQueriesError","pbi.error":{"code":"DatasetExecuteQueriesError","details":[{"code":"DetailsMessage","detail":{"type":1,"value":"Executing queries on a dataset with Row-Level Security (RLS) isn't supported for service principals."}}]}}}""");
        Assert.StartsWith("This semantic model has row-level security", PowerBiAdapter.ErrorMessage(rls.RootElement), StringComparison.Ordinal);

        using var denied = JsonDocument.Parse("""{"error":{"code":"PowerBINotAuthorizedException","pbi.error":{"code":"PowerBINotAuthorizedException","details":[]}}}""");
        Assert.Contains("Semantic model Execute Queries REST API", PowerBiAdapter.ErrorMessage(denied.RootElement), StringComparison.Ordinal);

        using var syntax = JsonDocument.Parse("""{"error":{"code":"DatasetExecuteQueriesError","pbi.error":{"details":[{"detail":{"value":"Query (1, 10) The syntax for 'x' is incorrect."}}]}}}""");
        Assert.Equal("Power BI: Query (1, 10) The syntax for 'x' is incorrect.", PowerBiAdapter.ErrorMessage(syntax.RootElement));
    }
}
