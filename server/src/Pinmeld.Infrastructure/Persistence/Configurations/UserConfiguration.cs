using Pinmeld.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Pinmeld.Infrastructure.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    /// <summary>Tours seen are kept one id per line.</summary>
    private static readonly ValueComparer<IReadOnlyList<string>> Lines = new(
        (a, b) => (a ?? Array.Empty<string>()).SequenceEqual(b ?? Array.Empty<string>()),
        v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s.GetHashCode(StringComparison.Ordinal))),
        v => v.ToList());

    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.HasKey(u => u.Id);
        builder.Property(u => u.Email).HasMaxLength(320);
        builder.Property(u => u.DisplayName).HasMaxLength(200);
        builder.Property(u => u.PreferredName).HasMaxLength(User.MaxPreferredNameLength);
        builder.Ignore(u => u.Name);
        builder.Property(u => u.AvatarUrl).HasMaxLength(2048);
        builder.Property(u => u.SecurityStamp).HasMaxLength(64);
        builder.Property(u => u.ToursSeen)
            .HasConversion(v => string.Join('\n', v), v => v.Split('\n', StringSplitOptions.RemoveEmptyEntries), Lines)
            .HasMaxLength(User.MaxToursSeen * (User.MaxTourIdLength + 1));
        builder.HasIndex(u => u.Email).IsUnique();
        builder.HasMany(u => u.Logins).WithOne().HasForeignKey(l => l.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class UserLoginConfiguration : IEntityTypeConfiguration<UserLogin>
{
    public void Configure(EntityTypeBuilder<UserLogin> builder)
    {
        builder.HasKey(l => new { l.Provider, l.Subject });
        builder.Property(l => l.Provider).HasMaxLength(64);
        builder.Property(l => l.Subject).HasMaxLength(255);

        // One account per provider per user.
        builder.HasIndex(l => new { l.UserId, l.Provider }).IsUnique();
    }
}
