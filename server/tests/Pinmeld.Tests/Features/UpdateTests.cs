using System.Net;
using System.Text;
using Pinmeld.Api.Features.Updates;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record UpdatesDto(
    string Current,
    string? ChecksOff,
    UpdateReleaseDto? Latest,
    bool UpdateAvailable,
    DateTimeOffset? CheckedAt,
    bool Auto,
    int InstallHour,
    UpdaterStatusDto Updater,
    string? InstallRequested,
    UpdateProgressDto? Installing,
    UpdateInstallDto? LastInstall);

public sealed record UpdateReleaseDto(string Version, string Url);

public sealed record UpdaterStatusDto(bool Connected, DateTimeOffset? NextAt, string? Image, string? Problem);

public sealed record UpdateProgressDto(string Version, string Step);

public sealed record UpdateInstallDto(string From, string To, bool Ok, string Message);

/// <summary>
/// Updates of Pinmeld itself: the server learns of a release from GitHub and tells its administrators, and the updater
/// (a container of its own, with its key) installs it when an administrator says so.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class UpdateTests(PinmeldApiFactory factory)
{
    [Fact]
    public void Reads_release_versions_and_not_development_builds()
    {
        Assert.Equal(new ReleaseVersion(1, 2, 3), ReleaseVersion.Parse("1.2.3"));
        Assert.Equal(new ReleaseVersion(1, 2, 3), ReleaseVersion.Parse("v1.2.3"));
        Assert.Equal(new ReleaseVersion(1, 2, 3), ReleaseVersion.Parse("1.2.3+4f2a9c1"));
        Assert.Null(ReleaseVersion.Parse("0.0.0-edge.12"));
        Assert.Null(ReleaseVersion.Parse("0.0.0-dev"));
        Assert.Null(ReleaseVersion.Parse("1.2"));
        Assert.Null(ReleaseVersion.Parse("latest"));
        Assert.True(ReleaseVersion.Parse("0.10.0") > ReleaseVersion.Parse("0.9.9"));
        Assert.True(ReleaseVersion.Parse("1.0.0") > ReleaseVersion.Parse("0.99.0"));
    }

    [Fact]
    public void Installs_when_asked_or_automatically_at_the_install_hour_but_never_retries_a_failure_by_itself()
    {
        var newer = new SavedRelease("999.0.0", "https://example.test/r", null);
        var saved = new SavedUpdates { Latest = newer };

        Assert.Null(UpdateService.Install(saved, 3, 3));
        Assert.Equal("999.0.0", UpdateService.Install(saved with { Auto = true }, 3, 3));
        Assert.Null(UpdateService.Install(saved with { Auto = true }, 4, 3));
        Assert.Equal("999.0.0", UpdateService.Install(saved with { InstallRequested = "999.0.0" }, 14, 3));

        var failed = new SavedInstall(UpdateService.Current, "999.0.0", false, "unhealthy", DateTimeOffset.UnixEpoch);
        Assert.Null(UpdateService.Install(saved with { Auto = true, LastInstall = failed }, 3, 3));
        Assert.Equal("999.0.0", UpdateService.Install(saved with { LastInstall = failed, InstallRequested = "999.0.0" }, 3, 3));

        // Nothing newer than this server: nothing to install.
        Assert.Null(UpdateService.Install(new SavedUpdates { Auto = true, Latest = newer with { Version = "0.0.1" } }, 3, 3));
    }

    [Fact]
    public async Task Admins_hear_of_a_release_once_and_the_updater_installs_it_when_asked()
    {
        var admin = await factory.SignInAsAdminAsync();
        factory.Outbound.Responders[$"{PinmeldApiFactory.ReleasesApi}/repos/"] = (_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {"tag_name":"v999.0.0","html_url":"https://github.test/pinmeld/releases/tag/v999.0.0","published_at":"2026-12-01T00:00:00Z"}
                """, Encoding.UTF8, "application/json"),
        };

        var checkedNow = await (await admin.PostAsync("/api/admin/updates/check", null)).ReadAsync<UpdatesDto>();
        Assert.Null(checkedNow.ChecksOff);
        Assert.Equal("999.0.0", checkedNow.Latest?.Version);
        Assert.True(checkedNow.UpdateAvailable);
        await (await admin.PostAsync("/api/admin/updates/check", null)).ReadAsync<UpdatesDto>();
        var announced = factory.Emails.Sent.Where(e => e.Subject == "Pinmeld 999.0.0 is available").ToList();
        Assert.Single(announced, e => e.To == PinmeldApiFactory.BootstrapAdminEmail);
        Assert.Contains("https://github.test/pinmeld/releases/tag/v999.0.0", announced[0].Text, StringComparison.Ordinal);

        var on = await (await admin.PutJsonAsync("/api/admin/updates", new { auto = true })).ReadAsync<UpdatesDto>();
        Assert.True(on.Auto);

        // Without the updater, nothing can install it.
        await admin.PostAsync("/api/admin/updates/install", null).ExpectAsync(HttpStatusCode.Conflict);

        // The updater's API needs its key, and isn't the admin's.
        using var stranger = factory.CreateClient();
        stranger.DefaultRequestHeaders.Add("X-Pinmeld-Csrf", "1");
        await stranger.PostJsonAsync("/api/updater/plan", new { image = "x" }).ExpectAsync(HttpStatusCode.NotFound);
        var asAdmin = await admin.PostJsonAsync("/api/updater/plan", new { image = "x" });
        Assert.Contains(asAdmin.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden });

        using var updater = factory.CreateClient();
        updater.DefaultRequestHeaders.Add(UpdateEndpoints.UpdaterKeyHeader, PinmeldApiFactory.UpdaterKey);
        updater.DefaultRequestHeaders.Add("X-Pinmeld-Csrf", "1");

        // An image built on the server can't be updated from the registry: the updater says so, and waits.
        var local = await updater.PostJsonAsync("/api/updater/plan", new { image = "pinmeld-server:local", problem = "The image is built on this server." });
        Assert.Equal("wait", (await local.Content.ReadAsStringAsync()).Trim());
        var seen = await (await admin.GetAsync("/api/admin/updates")).ReadAsync<UpdatesDto>();
        Assert.True(seen.Updater.Connected);
        Assert.Equal("The image is built on this server.", seen.Updater.Problem);
        await admin.PostAsync("/api/admin/updates/install", null).ExpectAsync(HttpStatusCode.Conflict);

        // From the registry: an admin asks, and the updater's next plan is to install it.
        await updater.PostJsonAsync("/api/updater/plan", new { image = "ghcr.io/kanyes/pinmeld-server:0.5.0" }).ExpectAsync(HttpStatusCode.OK);
        var requested = await (await admin.PostAsync("/api/admin/updates/install", null)).ReadAsync<UpdatesDto>();
        Assert.Equal("999.0.0", requested.InstallRequested);
        Assert.Null(requested.Installing);
        Assert.NotNull(requested.Updater.NextAt);
        var plan = await updater.PostJsonAsync("/api/updater/plan", new { image = "ghcr.io/kanyes/pinmeld-server:0.5.0" });
        Assert.Equal("install=999.0.0", (await plan.Content.ReadAsStringAsync()).Trim());

        async Task<UpdateProgressDto?> Progress() => (await (await admin.GetAsync("/api/admin/updates")).ReadAsync<UpdatesDto>()).Installing;
        Assert.Equal(new UpdateProgressDto("999.0.0", "backup"), await Progress());

        // It backs up the database first.
        var backup = (await (await updater.PostAsync("/api/updater/backup", null)).Content.ReadAsStringAsync()).Trim();
        Assert.StartsWith("ok=", backup, StringComparison.Ordinal);
        Assert.True(new FileInfo(backup[3..]).Length > 0);
        Assert.Equal(new UpdateProgressDto("999.0.0", "download"), await Progress());

        // The new version didn't come up: the updater went back, and the admins hear of it.
        await updater.PostJsonAsync("/api/updater/result", new { from = "0.5.0", to = "999.0.0", ok = false, message = "999.0.0 didn't become healthy." })
            .ExpectAsync(HttpStatusCode.OK);
        var after = await (await admin.GetAsync("/api/admin/updates")).ReadAsync<UpdatesDto>();
        Assert.Null(after.InstallRequested);
        Assert.Null(after.Installing);
        Assert.False(after.LastInstall!.Ok);
        Assert.Equal("999.0.0", after.LastInstall.To);
        Assert.Contains(factory.Emails.Sent, e => e.Subject == "Pinmeld couldn't update to 999.0.0" && e.Text.Contains("didn't become healthy", StringComparison.Ordinal));
        // ...and it isn't tried again by itself, even at the install hour.
        var again = await updater.PostJsonAsync("/api/updater/plan", new { image = "ghcr.io/kanyes/pinmeld-server:0.5.0" });
        Assert.Equal("wait", (await again.Content.ReadAsStringAsync()).Trim());

        await admin.PutJsonAsync("/api/admin/updates", new { auto = false }).ExpectAsync(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Only_instance_admins_see_or_change_updates()
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (member, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Admin");

        await member.GetAsync("/api/admin/updates").ExpectAsync(HttpStatusCode.Forbidden);
        await member.PutJsonAsync("/api/admin/updates", new { auto = true }).ExpectAsync(HttpStatusCode.Forbidden);
        await member.PostAsync("/api/admin/updates/install", null).ExpectAsync(HttpStatusCode.Forbidden);
    }
}
