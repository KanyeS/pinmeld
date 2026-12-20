using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Figma;
using Pinmeld.Domain.Organizations;
using Pinmeld.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Pinmeld.Infrastructure.Persistence.Configurations;

internal sealed class FigmaConnectionConfiguration : IEntityTypeConfiguration<FigmaConnection>
{
    private static readonly ValueComparer<IReadOnlyList<Guid>> Ids = new(
        (a, b) => (a ?? Array.Empty<Guid>()).SequenceEqual(b ?? Array.Empty<Guid>()),
        v => v.Aggregate(0, (h, id) => HashCode.Combine(h, id)),
        v => v.ToList());

    public void Configure(EntityTypeBuilder<FigmaConnection> builder)
    {
        builder.HasKey(c => c.Id);
        builder.Property(c => c.ProtectedToken).HasMaxLength(4000);
        builder.Property(c => c.TokenLogin).HasMaxLength(200);
        builder.Property(c => c.LastError).HasMaxLength(1000);

        // One per line, as feature patterns are kept.
        builder.Property(c => c.ProjectIds)
            .HasConversion(
                v => string.Join('\n', v),
                v => v.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToList(),
                Ids)
            .HasMaxLength(FigmaConnection.MaxProjects * 37);
        builder.HasIndex(c => c.OrganizationId).IsUnique();
        builder.HasOne<Organization>().WithMany().HasForeignKey(c => c.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class FigmaFileLinkConfiguration : IEntityTypeConfiguration<FigmaFileLink>
{
    public void Configure(EntityTypeBuilder<FigmaFileLink> builder)
    {
        builder.HasKey(l => l.Id);
        builder.Property(l => l.FileKey).HasMaxLength(FigmaFileLink.MaxKeyLength);
        builder.Property(l => l.Name).HasMaxLength(FigmaFileLink.MaxNameLength);
        builder.Property(l => l.Version).HasMaxLength(64);
        builder.Property(l => l.LastError).HasMaxLength(1000);
        builder.HasIndex(l => new { l.ProjectId, l.FileKey }).IsUnique();
        builder.HasIndex(l => l.OrganizationId);
        builder.HasIndex(l => l.FeatureId);
        builder.HasOne<Project>().WithMany().HasForeignKey(l => l.ProjectId).OnDelete(DeleteBehavior.Cascade);

        // A deleted feature leaves the file linked to the project.
        builder.HasOne<ProductFeature>().WithMany().HasForeignKey(l => l.FeatureId).OnDelete(DeleteBehavior.SetNull);
        builder.HasMany(l => l.Frames).WithOne().HasForeignKey(f => f.FileLinkId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class FigmaFrameConfiguration : IEntityTypeConfiguration<FigmaFrame>
{
    private static readonly ValueComparer<IReadOnlyList<string>> Lines = new(
        (a, b) => (a ?? Array.Empty<string>()).SequenceEqual(b ?? Array.Empty<string>()),
        v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s.GetHashCode(StringComparison.Ordinal))),
        v => v.ToList());

    public void Configure(EntityTypeBuilder<FigmaFrame> builder)
    {
        builder.HasKey(f => f.Id);
        builder.Property(f => f.NodeId).HasMaxLength(FigmaFrame.MaxNodeIdLength);
        builder.Property(f => f.Name).HasMaxLength(FigmaFileLink.MaxNameLength);
        builder.Property(f => f.PagePatterns)
            .HasConversion(v => string.Join('\n', v), v => v.Split('\n', StringSplitOptions.RemoveEmptyEntries), Lines)
            .HasMaxLength(ProductFeature.MaxPatterns * (ProductFeature.MaxPatternLength + 1));
        builder.Property(f => f.ImageKey).HasMaxLength(Domain.Storage.StoredObject.MaxKeyLength);
        builder.Property(f => f.RenderedVersion).HasMaxLength(64);
        builder.HasIndex(f => new { f.FileLinkId, f.NodeId }).IsUnique();
    }
}

internal sealed class FigmaDesignRefConfiguration : IEntityTypeConfiguration<FigmaDesignRef>
{
    public void Configure(EntityTypeBuilder<FigmaDesignRef> builder)
    {
        builder.HasKey(d => d.AnnotationId);
        builder.Property(d => d.FileKey).HasMaxLength(FigmaFileLink.MaxKeyLength);
        builder.Property(d => d.NodeId).HasMaxLength(FigmaFrame.MaxNodeIdLength);
        builder.Property(d => d.FrameName).HasMaxLength(FigmaFileLink.MaxNameLength);
        builder.Property(d => d.Version).HasMaxLength(64);
        builder.Property(d => d.FigmaCommentId).HasMaxLength(64);
        builder.HasIndex(d => d.FrameId);
        builder.HasOne<Annotation>().WithOne().HasForeignKey<FigmaDesignRef>(d => d.AnnotationId).OnDelete(DeleteBehavior.Cascade);

        // An unlinked frame leaves what it was on the comment.
        builder.HasOne<FigmaFrame>().WithMany().HasForeignKey(d => d.FrameId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class FigmaSiteSourceConfiguration : IEntityTypeConfiguration<FigmaSiteSource>
{
    public void Configure(EntityTypeBuilder<FigmaSiteSource> builder)
    {
        builder.HasKey(s => s.DocId);
        builder.Property(s => s.FileKey).HasMaxLength(FigmaFileLink.MaxKeyLength);
        builder.Property(s => s.FileName).HasMaxLength(FigmaFileLink.MaxNameLength);
        builder.Property(s => s.StartNodeId).HasMaxLength(FigmaFrame.MaxNodeIdLength);
        builder.Property(s => s.Version).HasMaxLength(64);
        builder.Property(s => s.Screens).HasMaxLength(200_000);
        builder.Property(s => s.SiteOrigin).HasMaxLength(300);
        builder.Property(s => s.SyncError).HasMaxLength(1000);
        builder.Property(s => s.WebhookId).HasMaxLength(64);
        builder.Property(s => s.ProtectedWebhookPasscode).HasMaxLength(1000);
        builder.HasIndex(s => s.OrganizationId);
        builder.HasIndex(s => s.FileKey);
        builder.HasIndex(s => s.WebhookId);
        builder.HasOne<Doc>().WithOne().HasForeignKey<FigmaSiteSource>(s => s.DocId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class FigmaCommentConfiguration : IEntityTypeConfiguration<FigmaComment>
{
    public void Configure(EntityTypeBuilder<FigmaComment> builder)
    {
        builder.HasKey(c => c.Id);
        builder.Property(c => c.FigmaId).HasMaxLength(64);
        builder.Property(c => c.Origin).HasMaxLength(16);
        builder.Property(c => c.AuthorName).HasMaxLength(200);
        builder.Property(c => c.AuthorAvatarUrl).HasMaxLength(1000);
        builder.HasIndex(c => new { c.DocId, c.FigmaId }).IsUnique();
        builder.HasIndex(c => c.AnnotationId);
        builder.HasIndex(c => c.ReplyId);
        builder.HasOne<Doc>().WithMany().HasForeignKey(c => c.DocId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Annotation>().WithMany().HasForeignKey(c => c.AnnotationId).OnDelete(DeleteBehavior.Cascade);
    }
}
