using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wedding_Proposal_BE.Features.Notification.InAppNotification.Domain.Entities;

namespace Wedding_Proposal_BE.Features.Notification.InAppNotification.Infrastructure.Configurations;

public class UserNotificationConfiguration : IEntityTypeConfiguration<UserNotification>
{
    public void Configure(EntityTypeBuilder<UserNotification> builder)
    {
        builder.ToTable("UserNotifications");
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Type).HasConversion<string>().HasMaxLength(40);
        builder.Property(n => n.Title).IsRequired().HasMaxLength(UserNotification.MaxTitleLength);
        builder.Property(n => n.Body).IsRequired().HasMaxLength(UserNotification.MaxBodyLength);
        builder.HasIndex(n => new { n.UserId, n.CreatedAt });
    }
}
