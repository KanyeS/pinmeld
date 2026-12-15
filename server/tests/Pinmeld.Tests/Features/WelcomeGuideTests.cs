using System.Net;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

/// <summary>The welcome guide: new people haven't seen it, the apps record when they have, and it's on unless an administrator turns it off.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class WelcomeGuideTests(PinmeldApiFactory factory)
{
    private sealed record WelcomeFeaturesDto(bool WelcomeGuide);

    private sealed record MeDto(Guid Id, bool Welcomed, WelcomeFeaturesDto Features, string[] ToursSeen);

    [Fact]
    public async Task New_people_have_not_been_welcomed_until_they_say_so_and_can_ask_for_it_again()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (member, _) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Commenter");

        using (var me = await member.GetAsync(new Uri("/api/me", UriKind.Relative)))
        {
            var dto = await me.ReadAsync<MeDto>();
            Assert.False(dto.Welcomed);
            Assert.True(dto.Features.WelcomeGuide);
        }

        using (var seen = await member.PatchJsonAsync("/api/me", new { welcomed = true }))
        {
            Assert.True((await seen.ReadAsync<MeDto>()).Welcomed);
        }

        // Changing something else leaves it alone.
        using (var renamed = await member.PatchJsonAsync("/api/me", new { preferredName = "Sam" }))
        {
            Assert.True((await renamed.ReadAsync<MeDto>()).Welcomed);
        }

        using (var again = await member.PatchJsonAsync("/api/me", new { welcomed = false }))
        {
            Assert.False((await again.ReadAsync<MeDto>()).Welcomed);
        }

        member.Dispose();
    }

    [Fact]
    public async Task Page_tours_seen_are_remembered_once_each_and_can_all_be_seen_again()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (member, _) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Commenter");

        using (var me = await member.GetAsync(new Uri("/api/me", UriKind.Relative)))
        {
            Assert.Empty((await me.ReadAsync<MeDto>()).ToursSeen);
        }

        using (var docs = await member.PatchJsonAsync("/api/me", new { tourSeen = "docs" }))
        {
            Assert.Equal(["docs"], (await docs.ReadAsync<MeDto>()).ToursSeen);
        }

        using (await member.PatchJsonAsync("/api/me", new { tourSeen = "kanban" }))
        {
        }

        // Seeing one again doesn't list it twice.
        using (var again = await member.PatchJsonAsync("/api/me", new { tourSeen = "docs" }))
        {
            Assert.Equal(["docs", "kanban"], (await again.ReadAsync<MeDto>()).ToursSeen);
        }

        using (var bad = await member.PatchJsonAsync("/api/me", new { tourSeen = "Docs\nkanban" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }

        using (var reset = await member.PatchJsonAsync("/api/me", new { toursAgain = true }))
        {
            Assert.Empty((await reset.ReadAsync<MeDto>()).ToursSeen);
        }

        member.Dispose();
    }
}
