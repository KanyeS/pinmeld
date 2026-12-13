using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pinmeld.Api.Features.DataSources;
using Pinmeld.Api.Features.DataSources.Adapters;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record SearchQueryRowDto(string Query, double? Clicks, double? Impressions, double? Ctr, double? Position);

public sealed record SiteMapSearchDto(string Source, double? Clicks, double? Impressions, double? Ctr, double? Position, List<SearchQueryRowDto> Queries);

/// <summary>Google Analytics 4 and Search Console, through one service account; and Search Console's numbers on site map pages.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class GoogleTests(PinmeldApiFactory factory)
{
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string Ga4Url = "https://analyticsdata.googleapis.com/v1beta/properties/";
    private const string ScUrl = "https://www.googleapis.com/webmasters/v3/sites/";

    private static readonly RSA Rsa = RSA.Create(2048);

    private static string Key(string email) => JsonSerializer.Serialize(new
    {
        type = "service_account", project_id = "shop", private_key_id = "k1", private_key = Rsa.ExportPkcs8PrivateKeyPem(), client_email = email,
        token_uri = "https://evil.example/token",
    });

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>Google's token endpoint, giving a token for any JWT our key signed.</summary>
    private void Tokens() =>
        factory.Outbound.Responders[TokenUrl] = (_, body) =>
        {
            var assertion = Uri.UnescapeDataString(body.Split('&').Single(p => p.StartsWith("assertion=", StringComparison.Ordinal))[10..]);
            var parts = assertion.Split('.');
            var signed = Rsa.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), FromBase64Url(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var claims = JsonDocument.Parse(FromBase64Url(parts[1]));
            var iss = claims.RootElement.GetProperty("iss").GetString()!;
            return signed && claims.RootElement.GetProperty("aud").GetString() == TokenUrl
                ? Json($$"""{"access_token":"ya29.{{iss}}","expires_in":3599,"token_type":"Bearer"}""")
                : Json("""{"error":"invalid_grant","error_description":"Invalid JWT Signature."}""", HttpStatusCode.BadRequest);
        };

    private static byte[] FromBase64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s + new string('=', (4 - (s.Length % 4)) % 4));
    }

    private static async Task<(HttpClient Admin, Guid OrgId, Guid ProjectId, HttpClient Commenter)> OrgAsync(PinmeldApiFactory factory)
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var project = await Scenario.CreateProjectAsync(admin, org.Id);
        var (commenter, _) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Commenter");
        return (admin, org.Id, project.Id, commenter);
    }

    private static async Task<DataSourceDto> ConnectAsync(HttpClient admin, Guid orgId, Guid projectId, string email, string property = "", string site = "")
    {
        using var response = await admin.PostJsonAsync($"/api/orgs/{orgId}/data-sources", new
        {
            // Named as people would: words the demo blocks inside ordinary ones (anal-ytics) are only checked on a demo server.
            kind = "google", name = "Google Analytics", settings = new { ga4Property = property, searchConsoleSite = site }, secrets = new { serviceAccount = Key(email) },
            spaces = new { general = false, projectIds = new[] { projectId } },
        });
        return await response.ReadAsync<DataSourceDto>(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Settings_and_the_key_are_checked()
    {
        var (admin, orgId, projectId, commenter) = await OrgAsync(factory);
        using var _ = admin;
        using var __ = commenter;
        async Task RefusedAsync(object settings, string key, string field)
        {
            using var response = await admin.PostJsonAsync($"/api/orgs/{orgId}/data-sources", new
            {
                kind = "google", name = "Google", settings, secrets = new { serviceAccount = key }, spaces = new { general = true, projectIds = Array.Empty<Guid>() },
            });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains(field, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        await RefusedAsync(new { }, Key("a@b.iam.gserviceaccount.com"), "ga4Property");
        await RefusedAsync(new { ga4Property = "G-ABC123" }, Key("a@b.iam.gserviceaccount.com"), "ga4Property");
        await RefusedAsync(new { searchConsoleSite = "example.com" }, Key("a@b.iam.gserviceaccount.com"), "searchConsoleSite");
        await RefusedAsync(new { ga4Property = "123" }, "not json", "serviceAccount");
        await RefusedAsync(new { ga4Property = "123" }, """{"type":"service_account","client_email":"a@b","private_key":"-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----\n"}""", "serviceAccount");

        Assert.Equal("123", GoogleAdapter.PropertyId("properties/123"));
        Assert.True(GoogleAdapter.Covers("sc-domain:example.com", new Uri("https://shop.example.com/a")));
        Assert.False(GoogleAdapter.Covers("sc-domain:example.com", new Uri("https://notexample.com/")));
        Assert.True(GoogleAdapter.Covers("https://www.example.com/", new Uri("https://www.example.com/shoes")));
        Assert.False(GoogleAdapter.Covers("https://www.example.com/", new Uri("https://example.com/shoes")));
    }

    [Fact]
    public async Task Analytics_charts_sign_in_as_the_service_account_and_break_down_by_a_dimension()
    {
        Tokens();
        var property = Random.Shared.NextInt64(100_000, 999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        factory.Outbound.Responders[$"{Ga4Url}{property}:runReport"] = (_, _) => Json("""
            {"dimensionHeaders":[{"name":"dateHour"},{"name":"country"}],"metricHeaders":[{"name":"activeUsers","type":"TYPE_INTEGER"}],
             "rows":[
               {"dimensionValues":[{"value":"2023111422"},{"value":"France"}],"metricValues":[{"value":"3"}]},
               {"dimensionValues":[{"value":"2023111422"},{"value":"Japan"}],"metricValues":[{"value":"9"}]},
               {"dimensionValues":[{"value":"2023111423"},{"value":"Japan"}],"metricValues":[{"value":"4"}]},
               {"dimensionValues":[{"value":"2023111423"},{"value":"Peru"}],"metricValues":[{"value":"1"}]}
             ]}
            """);
        factory.Outbound.Responders[$"{Ga4Url}{property}/metadata"] = (_, _) => Json("""
            {"metrics":[{"apiName":"activeUsers","uiName":"Active users"}],"dimensions":[{"apiName":"country","uiName":"Country"},{"apiName":"customEvent:plan","uiName":"Plan"}]}
            """);
        var (admin, orgId, projectId, commenter) = await OrgAsync(factory);
        using var _ = admin;
        using var __ = commenter;
        var email = $"charts-{property}@shop.iam.gserviceaccount.com";
        var source = await ConnectAsync(admin, orgId, projectId, email, property: property);

        using (var test = await admin.PostAsync(new Uri($"/api/orgs/{orgId}/data-sources/{source.Id}/test", UriKind.Relative), null))
        {
            Assert.Equal(new TestResultDto(true, null), await test.ReadAsync<TestResultDto>());
        }

        using (var catalog = await commenter.GetAsync(new Uri($"/api/orgs/{orgId}/data-sources/{source.Id}/catalog?projectId={projectId}", UriKind.Relative)))
        {
            var body = await catalog.Content.ReadAsStringAsync();
            Assert.Contains("\"customEvent:plan\"", body, StringComparison.Ordinal);
            Assert.Contains("\"ga4:dimension\"", body, StringComparison.Ordinal);
            Assert.DoesNotContain("searchconsole", body, StringComparison.Ordinal);
        }

        using var created = await commenter.PostJsonAsync($"/api/orgs/{orgId}/metrics", new
        {
            projectId, dataSourceId = source.Id, name = "Analytics: visitors by country",
            query = new { api = "ga4", metrics = new[] { "activeUsers" }, breakdown = "country", over = "time", limit = 2, filter = new { dimension = "pagePath", match = "beginsWith", value = "/shop" } },
        });
        var metric = await created.ReadAsync<MetricDto>(HttpStatusCode.Created);
        using var query = await commenter.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { from = "2023-11-14T20:00:00Z", to = "2023-11-15T00:00:00Z" });
        var result = await query.ReadAsync<QueryResultDto>();

        Assert.Equal(["time", "Japan", "France"], result.Columns.Select(c => c.Name)); // the two biggest
        Assert.True(result.Truncated);
        Assert.Equal(new DateTimeOffset(2023, 11, 14, 22, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), result.Rows[0][0].GetInt64());
        Assert.Equal((9.0, 3.0), (result.Rows[0][1].GetDouble(), result.Rows[0][2].GetDouble()));
        Assert.Equal(JsonValueKind.Null, result.Rows[1][2].ValueKind);

        var (sent, body2) = Assert.Single(factory.Outbound.To($"{Ga4Url}{property}:runReport"));
        Assert.Equal($"Bearer ya29.{email}", sent.Headers.Authorization?.ToString());
        using var request = JsonDocument.Parse(body2);
        Assert.Equal("2023-11-14", request.RootElement.GetProperty("dateRanges")[0].GetProperty("startDate").GetString());
        Assert.Equal(["dateHour", "country"], request.RootElement.GetProperty("dimensions").EnumerateArray().Select(d => d.GetProperty("name").GetString()));
        Assert.Equal("BEGINS_WITH", request.RootElement.GetProperty("dimensionFilter").GetProperty("filter").GetProperty("stringFilter").GetProperty("matchType").GetString());

        // One token served the test, the catalog and the query: it's kept until near its end. The key's own token_uri isn't used.
        Assert.Single(factory.Outbound.To(TokenUrl), t => Issuer(t.Body) == email);
        Assert.Empty(factory.Outbound.To("https://evil.example"));

        // A query Google can't answer is refused before it's asked.
        await commenter.PostJsonAsync($"/api/orgs/{orgId}/metrics", new
        {
            projectId, dataSourceId = source.Id, name = "Bad", query = new { api = "ga4", metrics = new[] { "activeUsers", "sessions" }, breakdown = "country" },
        }).ExpectAsync(HttpStatusCode.BadRequest);
    }

    /// <summary>Who signed a token request's JWT.</summary>
    private static string? Issuer(string body)
    {
        var assertion = Uri.UnescapeDataString(body.Split('&').Single(p => p.StartsWith("assertion=", StringComparison.Ordinal))[10..]);
        using var claims = JsonDocument.Parse(FromBase64Url(assertion.Split('.')[1]));
        return claims.RootElement.GetProperty("iss").GetString();
    }

    [Fact]
    public async Task Site_map_pages_show_their_search_console_numbers()
    {
        Tokens();
        var domain = $"shop{Guid.NewGuid():N}.example";
        var site = $"sc-domain:{domain}";
        var page = $"https://www.{domain}/shoes";
        factory.Outbound.Responders[$"{ScUrl}{Uri.EscapeDataString(site)}/searchAnalytics/query"] = (_, body) =>
            body.Contains("\"query\"", StringComparison.Ordinal)
                ? Json("""{"rows":[{"keys":["red shoes"],"clicks":30,"impressions":400,"ctr":0.075,"position":3.21},{"keys":["shoes"],"clicks":5,"impressions":900,"ctr":0.00555,"position":11.6}]}""")
                : Json("""{"rows":[{"clicks":35,"impressions":1300,"ctr":0.0269,"position":8.43}]}""");
        var (admin, orgId, projectId, commenter) = await OrgAsync(factory);
        using var _ = admin;
        using var __ = commenter;
        using var created = await commenter.PostJsonAsync($"/api/orgs/{orgId}/docs", new { title = $"Shop map {Guid.NewGuid():N}", kind = "sitemap", projectId });
        var map = await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created);
        var search = new Uri($"/api/docs/{map.Id}/sitemap/search?url={Uri.EscapeDataString(page)}", UriKind.Relative);

        await commenter.GetAsync(search).ExpectAsync(HttpStatusCode.NotFound); // no Search Console here yet
        await ConnectAsync(admin, orgId, projectId, "search@shop.iam.gserviceaccount.com", site: site);

        using var response = await commenter.GetAsync(search);
        var numbers = await response.ReadAsync<SiteMapSearchDto>();
        Assert.Equal(("Google Analytics", 35.0, 1300.0, 2.69, 8.4), (numbers.Source, numbers.Clicks, numbers.Impressions, numbers.Ctr, numbers.Position));
        Assert.Equal(["red shoes", "shoes"], numbers.Queries.Select(q => q.Query));
        Assert.Equal(7.5, numbers.Queries[0].Ctr);

        var sent = factory.Outbound.To($"{ScUrl}{Uri.EscapeDataString(site)}").Select(r => JsonDocument.Parse(r.Body).RootElement).ToList();
        Assert.Equal(2, sent.Count);
        Assert.All(sent, s => Assert.Equal(page, s.GetProperty("dimensionFilterGroups")[0].GetProperty("filters")[0].GetProperty("expression").GetString()));

        // A page on another site has none.
        await commenter.GetAsync(new Uri($"/api/docs/{map.Id}/sitemap/search?url={Uri.EscapeDataString("https://elsewhere.example/")}", UriKind.Relative))
            .ExpectAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Refusals_say_who_to_give_access_to()
    {
        Tokens();
        var property = Random.Shared.NextInt64(100_000, 999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        factory.Outbound.Responders[$"{Ga4Url}{property}/metadata"] = (_, _) =>
            Json("""{"error":{"code":403,"message":"User does not have sufficient permissions for this property.","status":"PERMISSION_DENIED"}}""", HttpStatusCode.Forbidden);
        var (admin, orgId, projectId, commenter) = await OrgAsync(factory);
        using var _ = admin;
        using var __ = commenter;
        var source = await ConnectAsync(admin, orgId, projectId, "nobody@shop.iam.gserviceaccount.com", property: property);

        using var test = await admin.PostAsync(new Uri($"/api/orgs/{orgId}/data-sources/{source.Id}/test", UriKind.Relative), null);
        var result = await test.ReadAsync<TestResultDto>();
        Assert.False(result.Ok);
        Assert.StartsWith("Google: User does not have sufficient permissions", result.Error, StringComparison.Ordinal);
        Assert.Contains("nobody@shop.iam.gserviceaccount.com is a Viewer of the Analytics property", result.Error, StringComparison.Ordinal);
    }
}
