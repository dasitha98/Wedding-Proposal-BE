using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wedding_Proposal_BE.Features.Advertisements.Domain.Entities;

namespace Wedding_Proposal_BE.Features.Advertisements.Infrastructure.Configurations;

public class AdvertisementConfiguration : IEntityTypeConfiguration<Advertisement>
{
    public void Configure(EntityTypeBuilder<Advertisement> builder)
    {
        builder.ToTable("Advertisements");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Advertiser).HasMaxLength(Advertisement.MaxAdvertiserLength).IsRequired();
        builder.Property(a => a.Headline).HasMaxLength(Advertisement.MaxHeadlineLength).IsRequired();
        builder.Property(a => a.ImageUrl).HasMaxLength(Advertisement.MaxUrlLength).IsRequired();
        builder.Property(a => a.LinkUrl).HasMaxLength(Advertisement.MaxUrlLength).IsRequired();
        builder.Property(a => a.CtaLabel).HasMaxLength(Advertisement.MaxCtaLabelLength);
        builder.HasIndex(a => new { a.IsActive, a.DisplayOrder });
    }
}
