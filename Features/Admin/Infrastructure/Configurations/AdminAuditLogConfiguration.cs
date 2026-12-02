using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wedding_Proposal_BE.Features.Admin.Domain.Entities;

namespace Wedding_Proposal_BE.Features.Admin.Infrastructure.Configurations;

public class AdminAuditLogConfiguration : IEntityTypeConfiguration<AdminAuditLog>
{
    public void Configure(EntityTypeBuilder<AdminAuditLog> builder)
    {
        builder.ToTable("AdminAuditLogs");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.ActorEmail).HasMaxLength(256);
        builder.Property(l => l.Action).HasMaxLength(128);
        builder.Property(l => l.HttpMethod).HasMaxLength(10);
        builder.Property(l => l.Path).HasMaxLength(512);
        builder.Property(l => l.TargetLabel).HasMaxLength(256);
        builder.Property(l => l.Details).HasMaxLength(AdminAuditLog.MaxDetailsLength);
        builder.Property(l => l.IpAddress).HasMaxLength(64);
        builder.HasIndex(l => l.CreatedAt);
        builder.HasIndex(l => l.ActorUserId);
    }
}
