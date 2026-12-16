using Pinmeld.Domain.Authorization;

namespace Pinmeld.Domain.Organizations;

public sealed class Organization
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required string Name { get; set; }

    /// <summary>The role given to people who join automatically through an allowed domain.</summary>
    public Role DefaultRole { get; set; } = Role.Viewer;

    public DateTime CreatedAt { get; init; }

    /// <summary>The most its files and docs may take up, set by an instance administrator; null for the instance's default for organisations.</summary>
    public long? StorageLimitBytes { get; set; }

    /// <summary>How the organisation's docs look by default (picker colours, and icons and colours per kind); null to use the instance's.</summary>
    public Settings.DocTheme? DocTheme { get; set; }

    /// <summary>Fields added to every task on the organisation's kanbans, besides each kanban's own; null for none.</summary>
    public Settings.TaskFields? TaskFields { get; set; }

    /// <summary>
    /// For a personal vault, the one person it belongs to; null for an ordinary organisation. A vault is an organisation
    /// with exactly one member, its owner, as Owner: nobody else can join it, be invited or be given access, instance
    /// administrators included, and nothing in it can be shared. Its docs can link to and show what its owner can see in
    /// their other organisations, and can be moved into one of those (never the other way).
    /// </summary>
    public Guid? PersonalUserId { get; init; }

    public bool IsPersonal => PersonalUserId is not null;

    public List<OrganizationDomain> Domains { get; init; } = [];

    public List<OrganizationMember> Members { get; init; } = [];
}

/// <summary>
/// A domain whose users join this organisation automatically on first sign-in: a Google Workspace domain (the <c>hd</c> claim),
/// or a domain an OIDC provider is configured as the authority for (its <c>VerifiedDomains</c>).
/// Each domain belongs to at most one organisation on an instance.
/// </summary>
public sealed class OrganizationDomain
{
    public required Guid OrganizationId { get; init; }

    /// <summary>Lower-case domain, e.g. <c>acme.com</c>.</summary>
    public required string Domain { get; init; }
}

public sealed class OrganizationMember
{
    public required Guid OrganizationId { get; init; }

    public required Guid UserId { get; init; }

    public required Role Role { get; set; }

    public DateTime JoinedAt { get; init; }

    public Users.User? User { get; init; }
}
