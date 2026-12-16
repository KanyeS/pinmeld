using System.Text.Json;
using Pinmeld.Domain.Organizations;
using Pinmeld.Domain.Settings;
using Pinmeld.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Pinmeld.Infrastructure.Persistence.Configurations;

internal sealed class OrganizationConfiguration : IEntityTypeConfiguration<Organization>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<Organization> builder)
    {
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Name).HasMaxLength(200);
        builder.Ignore(o => o.IsPersonal);
        // One vault per person.
        builder.HasIndex(o => o.PersonalUserId).IsUnique().HasFilter("\"PersonalUserId\" IS NOT NULL");
        builder.HasOne<User>().WithMany().HasForeignKey(o => o.PersonalUserId).OnDelete(DeleteBehavior.Cascade);
        // Stored as JSON: it's only ever read and written whole. Set again (not changed in place) to save a change.
        builder.Property(o => o.DocTheme).HasConversion(
            theme => theme == null ? null : JsonSerializer.Serialize(theme, Json),
            json => json == null ? null : JsonSerializer.Deserialize<DocTheme>(json, Json));
        builder.Property(o => o.TaskFields).HasConversion(
            fields => fields == null ? null : JsonSerializer.Serialize(fields, Json),
            json => json == null ? null : JsonSerializer.Deserialize<TaskFields>(json, Json));
        builder.HasMany(o => o.Domains).WithOne().HasForeignKey(d => d.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(o => o.Members).WithOne().HasForeignKey(m => m.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class OrganizationDomainConfiguration : IEntityTypeConfiguration<OrganizationDomain>
{
    public void Configure(EntityTypeBuilder<OrganizationDomain> builder)
    {
        // The domain is the key: one domain maps to at most one organisation on the instance.
        builder.HasKey(d => d.Domain);
        builder.Property(d => d.Domain).HasMaxLength(253);
        builder.HasIndex(d => d.OrganizationId);
    }
}

internal sealed class OrganizationMemberConfiguration : IEntityTypeConfiguration<OrganizationMember>
{
    public void Configure(EntityTypeBuilder<OrganizationMember> builder)
    {
        builder.HasKey(m => new { m.OrganizationId, m.UserId });
        builder.HasIndex(m => m.UserId);
        builder.HasOne(m => m.User).WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class InvitationConfiguration : IEntityTypeConfiguration<Invitation>
{
    public void Configure(EntityTypeBuilder<Invitation> builder)
    {
        builder.HasKey(i => i.Id);
        builder.Property(i => i.Email).HasMaxLength(320);
        builder.HasIndex(i => i.Email);
        builder.HasIndex(i => i.OrganizationId);
        builder.HasOne<Organization>().WithMany().HasForeignKey(i => i.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(i => i.InvitedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
