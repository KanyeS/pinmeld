using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Presence;
using Pinmeld.Tests.Features;
using Pinmeld.Tests.Infrastructure;
using Pinmeld.Tests.Security;

namespace Pinmeld.Tests.Database;

/// <summary>
/// Reading more things takes bigger queries, not more of them. A query run once for each thing (in a loop) is quick in a
/// small test and slow in a big organisation, so these tests count queries instead of timing them.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed partial class QueryCountTests(PinmeldApiFactory factory)
{
    private const int More = 6;

    /// <summary>The routes come from the running app, so a new endpoint is tried without anyone remembering to.</summary>
    [Fact]
    public async Task Reading_a_bigger_organisation_doesnt_repeat_queries()
    {
        using var root = await factory.SignInAsAdminAsync();
        using var organization = await SampleOrganization.CreateAsync(factory);
        await organization.GrowAsync(factory, 2); // EF writes a list of one differently
        var bodies = await RequestBodies.LoadAsync(organization.Admin);
        var routes = Route.All(factory).Where(r => r.Method == "GET" && r.Pattern.StartsWith("/api/", StringComparison.Ordinal)).ToList();

        async Task<Dictionary<string, IReadOnlyList<string>>> ReadAllAsync()
        {
            var read = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var route in routes)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, route.Path(name => organization.Id(route, name)) + bodies.QueryFor(route));
                var caller = route.Pattern.StartsWith("/api/admin/", StringComparison.Ordinal) ? root : organization.Admin;
                var (response, queries) = await factory.Queries.SendAsync(caller, request);
                using (response)
                {
                    if (response.StatusCode == HttpStatusCode.OK)
                    {
                        read[route.Name] = queries;
                    }
                }
            }

            return read;
        }

        await ReadAllAsync(); // fills the caches
        var before = await ReadAllAsync();
        await organization.GrowAsync(factory, More);
        var after = await ReadAllAsync();

        Assert.True(after.Count >= 60, $"Only {after.Count} reads worked:\n" + string.Join('\n', after.Keys));
        var problems = after.Where(a => before.ContainsKey(a.Key))
            .SelectMany(a => Repeated(before[a.Key], a.Value).Select(r => $"{a.Key}: {r}")).ToList();
        Assert.True(problems.Count == 0,
            "These run a query again for each thing they read. Get them all in one query (Where(x => ids.Contains(x.Id))) before the loop:\n\n"
            + string.Join("\n\n", problems));
    }

    [Fact]
    public async Task Moving_a_bigger_folder_doesnt_repeat_queries()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);

        async Task<IReadOnlyList<string>> MoveAsync(int docs)
        {
            var folder = $"Folder {Guid.NewGuid():N}";
            for (var i = 0; i < docs; i++)
            {
                await admin.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = $"Doc {i}", folder }).ExpectAsync(HttpStatusCode.Created);
            }

            using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/orgs/{org.Id}/docs/folders")
            {
                Content = JsonContent.Create(new { from = folder, to = $"{folder} moved" }),
            };
            var (response, queries) = await factory.Queries.SendAsync(admin, request);
            using (response)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }

            return queries;
        }

        var before = await MoveAsync(2);
        AssertNotRepeated(before, await MoveAsync(2 + More));
    }

    /// <summary>The server does this every few seconds, for everyone with a doc open.</summary>
    [Fact]
    public async Task Checking_who_may_keep_docs_open_doesnt_repeat_queries_for_each_tab_and_doc()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (member, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Commenter");
        using var client = member;
        var connections = factory.Services.GetServices<ILiveConnections>().OfType<DocsConnections>().Single();
        var tabs = new List<DocsProbe>();

        async Task OpenTabAsync()
        {
            var tab = await DocsProbe.ConnectAsync(factory, client);
            tabs.Add(tab);
            for (var i = 0; i < More; i++)
            {
                using var created = await client.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = $"Doc {Guid.NewGuid():N}" });
                await tab.OpenAsync((await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id);
            }
        }

        await OpenTabAsync();
        var before = await QueryRecorder.CollectAsync(() => connections.RevalidateAsync(CancellationToken.None));
        await OpenTabAsync();
        await OpenTabAsync();
        var after = await QueryRecorder.CollectAsync(() => connections.RevalidateAsync(CancellationToken.None));

        Assert.NotEmpty(before);
        AssertNotRepeated(before, after);
        foreach (var tab in tabs)
        {
            await tab.DisposeAsync();
        }
    }

    private static void AssertNotRepeated(IReadOnlyList<string> before, IReadOnlyList<string> after) =>
        Assert.True(!Repeated(before, after).Any(), string.Join("\n\n", Repeated(before, after)));

    /// <summary>
    /// The queries run at least twice more in <paramref name="after"/>: once more can be a cache that ran out. Only reads
    /// count, as EF saves each row with a statement of its own on SQLite.
    /// </summary>
    private static IEnumerable<string> Repeated(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        var counts = before.Where(IsRead).CountBy(Shape).ToDictionary(StringComparer.Ordinal);
        return after.Where(IsRead).CountBy(Shape).Where(q => q.Value >= counts.GetValueOrDefault(q.Key) + 2)
            .Select(q => $"{counts.GetValueOrDefault(q.Key)} times, then {q.Value} with {More} more of everything:\n{q.Key}");
    }

    private static bool IsRead(string sql) => sql.TrimStart().StartsWith("SELECT", StringComparison.Ordinal);

    /// <summary>A query without how many values its lists have, which EF writes out one by one.</summary>
    private static string Shape(string sql) => ValueList().Replace(sql, "(@list)");

    [GeneratedRegex(@"\(@\w+(?:, @\w+)*\)")]
    private static partial Regex ValueList();
}
