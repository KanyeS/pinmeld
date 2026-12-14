using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

/// <summary>The welcome guide: new people haven't seen it, the apps record when they have, and it's on unless an administrator turns it off.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class WelcomeGuideTests(PinmeldApiFactory factory)
{
    private sealed record WelcomeFeaturesDto(bool WelcomeGuide);

    private sealed record MeDto(Guid Id, bool Welcomed, WelcomeFeaturesDto Features);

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
}
