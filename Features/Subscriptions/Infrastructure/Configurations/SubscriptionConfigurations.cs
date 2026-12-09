using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Entities;

namespace Wedding_Proposal_BE.Features.Subscriptions.Infrastructure.Configurations;

public class SubscriptionConfiguration : IEntityTypeConfiguration<Subscription>
{
    public void Configure(EntityTypeBuilder<Subscription> builder)
    {
        builder.ToTable("Subscriptions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.PlanCode).HasMaxLength(40);
        builder.Property(s => s.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(s => s.Source).HasConversion<string>().HasMaxLength(16);
        builder.Property(s => s.Note).HasMaxLength(Subscription.MaxNoteLength);

        // A member's periods (membership page, Gold sync), and the expiry job's scan.
        builder.HasIndex(s => new { s.UserId, s.Status });
        builder.HasIndex(s => new { s.Status, s.EndsAt });
        builder.HasIndex(s => s.PaymentId).IsUnique().HasFilter("\"PaymentId\" IS NOT NULL");
    }
}

public class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        builder.ToTable("Payments");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.OrderReference).HasMaxLength(20);
        builder.Property(p => p.PlanCode).HasMaxLength(40);
        builder.Property(p => p.Amount).HasPrecision(12, 2);
        builder.Property(p => p.Currency).HasMaxLength(3);
        builder.Property(p => p.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(p => p.Method).HasConversion<string>().HasMaxLength(16);
        builder.Property(p => p.Gateway).HasMaxLength(40);
        builder.Property(p => p.SlipKey).HasMaxLength(300);
        builder.Property(p => p.SlipContentType).HasMaxLength(100);
        builder.Property(p => p.SlipFileName).HasMaxLength(Payment.MaxSlipFileNameLength);
        builder.Property(p => p.RejectionReason).HasMaxLength(Payment.MaxNoteLength);
        builder.Property(p => p.GatewayReference).HasMaxLength(Payment.MaxReferenceLength);
        builder.Property(p => p.Note).HasMaxLength(Payment.MaxNoteLength);
        builder.Property(p => p.Version).IsConcurrencyToken();

        builder.HasIndex(p => p.OrderReference).IsUnique();
        builder.HasIndex(p => new { p.UserId, p.CreatedAt });
        builder.HasIndex(p => new { p.Status, p.CreatedAt });

        // At most one checkout waiting per member, enforced by Postgres even when two
        // checkouts race (a double tap): the second insert fails and the first is reused.
        builder.HasIndex(p => p.UserId)
            .IsUnique()
            .HasFilter("\"Status\" = 'Pending'")
            .HasDatabaseName("IX_Payments_UserId_OnePending");
    }
}
