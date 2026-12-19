using Pinmeld.Domain.Authorization;

namespace Pinmeld.Tests.Domain;

/// <summary>
/// The access rules hold for every case there is, not just the ones picked in <see cref="AccessPolicyTests"/>. There are few
/// enough roles, permissions and short paths (a product, its feature, a doc) to try them all, which proves it for those.
/// </summary>
public sealed class AccessRulesTests
{
    private static readonly Role[] Roles = Enum.GetValues<Role>();
    private static readonly Role[] Grantable = [.. Roles.Where(PermissionPolicy.IsGrantable)];
    private static readonly Role?[] OrganizationRoles = [null, .. Roles.Select(r => (Role?)r)];

    /// <summary>Every level there can be: any set of grantable roles, restricted or not.</summary>
    private static readonly AccessLevel[] Levels =
    [
        .. Enumerable.Range(0, 1 << Grantable.Length)
            .Select(bits => Grantable.Where((_, i) => (bits & (1 << i)) != 0).ToArray())
            .SelectMany(roles => new[] { new AccessLevel(roles), new AccessLevel(roles, IsRestricted: true) }),
    ];

    private static IEnumerable<AccessLevel[]> Paths() =>
        Levels.Select(a => new[] { a })
            .Concat(Levels.SelectMany(a => Levels.Select(b => new[] { a, b })))
            .Concat(Levels.SelectMany(a => Levels.SelectMany(b => Levels.Select(c => new[] { a, b, c }))));

    private static int Rank(Role? role) => role is { } r ? (int)r : 0;

    [Fact]
    public void Every_permission_has_a_lowest_role_and_every_role_above_it_has_it_too()
    {
        foreach (var permission in Enum.GetValues<Permission>())
        {
            var minimum = PermissionPolicy.MinimumRole(permission);
            Assert.All(Roles, role => Assert.Equal(role >= minimum, role.Grants(permission)));
        }
    }

    [Fact]
    public void Nobody_outside_the_organisation_gets_in_and_its_Admins_always_do()
    {
        foreach (var path in Paths())
        {
            Assert.Null(AccessPolicy.Resolve(null, path));
            Assert.Equal(Role.Admin, AccessPolicy.Resolve(Role.Admin, path));
            Assert.Equal(Role.Owner, AccessPolicy.Resolve(Role.Owner, path));
        }
    }

    [Fact]
    public void Members_only_get_a_role_someone_granted_them_on_the_path()
    {
        foreach (var path in Paths())
        {
            var role = AccessPolicy.Resolve(Role.Viewer, path);
            Assert.True(role is null || path.Any(level => level.Roles.Contains(role.Value)));
            // The organisation role itself (below Admin) gives nothing on an item.
            Assert.Equal(role, AccessPolicy.Resolve(Role.Manager, path));
        }
    }

    [Fact]
    public void Taking_a_grant_away_or_restricting_an_item_never_gives_anyone_more()
    {
        foreach (var path in Paths())
        {
            foreach (var orgRole in OrganizationRoles)
            {
                var before = Rank(AccessPolicy.Resolve(orgRole, path));
                for (var i = 0; i < path.Length; i++)
                {
                    foreach (var granted in path[i].Roles)
                    {
                        Assert.True(Rank(AccessPolicy.Resolve(orgRole, With(path, i, path[i] with { Roles = [.. path[i].Roles.Where(r => r != granted)] }))) <= before);
                    }

                    Assert.True(Rank(AccessPolicy.Resolve(orgRole, With(path, i, path[i] with { IsRestricted = true }))) <= before);
                }
            }
        }
    }

    [Fact]
    public void Only_people_with_access_see_an_item_and_an_audience_only_ever_hides_it()
    {
        var (mine, other) = (Guid.NewGuid(), Guid.NewGuid());
        IReadOnlySet<Guid>[] teams = [new HashSet<Guid>(), new HashSet<Guid> { mine }];
        Guid[][] audiences = [[], [mine], [other], [mine, other]];
        foreach (var role in OrganizationRoles)
        {
            foreach (var team in teams)
            {
                var everyone = AccessPolicy.CanSee(role, [], team);
                Assert.Equal(role is not null, everyone);
                foreach (var audience in audiences)
                {
                    var sees = AccessPolicy.CanSee(role, audience, team);
                    Assert.True(everyone || !sees);
                    Assert.Equal(role is not null && (audience.Length == 0 || role >= Role.Editor || audience.Any(team.Contains)), sees);
                }
            }
        }
    }

    private static AccessLevel[] With(AccessLevel[] path, int index, AccessLevel level)
    {
        var copy = (AccessLevel[])path.Clone();
        copy[index] = level;
        return copy;
    }
}
