using Pinmeld.Domain.DataSources;
using Pinmeld.Domain.Organizations;
using Pinmeld.Domain.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Pinmeld.Infrastructure.Persistence.Configurations;

internal sealed class DataSourceConfiguration : IEntityTypeConfiguration<DataSource>
{
    public void Configure(EntityTypeBuilder<DataSource> builder)
    {
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Kind).HasMaxLength(32);
        builder.Property(s => s.Name).HasMaxLength(100);
        builder.Property(s => s.LastError).HasMaxLength(500);
        builder.HasIndex(s => s.OrganizationId);
        builder.HasOne<Organization>().WithMany().HasForeignKey(s => s.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DataSourceShareConfiguration : IEntityTypeConfiguration<DataSourceShare>
{
    public void Configure(EntityTypeBuilder<DataSourceShare> builder)
    {
        builder.HasKey(s => s.Id);
        builder.HasIndex(s => new { s.DataSourceId, s.ProjectId });
        builder.HasIndex(s => s.ProjectId);
        builder.HasOne<DataSource>().WithMany().HasForeignKey(s => s.DataSourceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Project>().WithMany().HasForeignKey(s => s.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DataSourceSchemaConfiguration : IEntityTypeConfiguration<DataSourceSchema>
{
    public void Configure(EntityTypeBuilder<DataSourceSchema> builder)
    {
        builder.HasKey(s => s.DataSourceId);
        builder.Property(s => s.Hash).HasMaxLength(64);
        builder.Property(s => s.LastError).HasMaxLength(500);
        builder.HasOne<DataSource>().WithOne().HasForeignKey<DataSourceSchema>(s => s.DataSourceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class MetricConfiguration : IEntityTypeConfiguration<Metric>
{
    public void Configure(EntityTypeBuilder<Metric> builder)
    {
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Name).HasMaxLength(Metric.MaxNameLength);
        builder.Property(m => m.Description).HasMaxLength(500);
        builder.Property(m => m.DefaultRange).HasMaxLength(16);
        builder.HasIndex(m => new { m.OrganizationId, m.ProjectId });
        builder.HasIndex(m => m.DataSourceId);
        builder.HasOne<Organization>().WithMany().HasForeignKey(m => m.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Project>().WithMany().HasForeignKey(m => m.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<DataSource>().WithMany().HasForeignKey(m => m.DataSourceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class MetricCommentConfiguration : IEntityTypeConfiguration<MetricComment>
{
    public void Configure(EntityTypeBuilder<MetricComment> builder)
    {
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Text).HasMaxLength(MetricComment.MaxTextLength);
        builder.Property(c => c.Series).HasMaxLength(MetricComment.MaxSeriesLength);
        builder.HasIndex(c => new { c.MetricId, c.Time });
        builder.HasIndex(c => c.ParentId);
        builder.HasOne<Metric>().WithMany().HasForeignKey(c => c.MetricId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<MetricComment>().WithMany().HasForeignKey(c => c.ParentId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class MetricSnapshotConfiguration : IEntityTypeConfiguration<MetricSnapshot>
{
    public void Configure(EntityTypeBuilder<MetricSnapshot> builder)
    {
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Name).HasMaxLength(Metric.MaxNameLength);
        builder.HasIndex(s => s.MetricId);
        builder.HasIndex(s => s.OrganizationId);
        builder.HasOne<Organization>().WithMany().HasForeignKey(s => s.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Project>().WithMany().HasForeignKey(s => s.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Metric>().WithMany().HasForeignKey(s => s.MetricId).OnDelete(DeleteBehavior.SetNull);
    }
}
