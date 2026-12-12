namespace Wedding_Proposal_BE.Features.Advertisements.Domain.Entities;

/// An ad shown in the left menu of the member web app. Managed by super admins only.
public class Advertisement
{
    public const int MaxAdvertiserLength = 80;
    public const int MaxHeadlineLength = 100;
    public const int MaxCtaLabelLength = 24;
    public const int MaxUrlLength = 500;

    public Guid Id { get; private set; }
    public string Advertiser { get; private set; } = string.Empty;
    public string Headline { get; private set; } = string.Empty;
    public string ImageUrl { get; private set; } = string.Empty;
    public string LinkUrl { get; private set; } = string.Empty;
    public string? CtaLabel { get; private set; }
    /// Lower comes first.
    public int DisplayOrder { get; private set; }
    public bool IsActive { get; private set; }
    /// First day it is shown (UTC date); null shows it straight away.
    public DateOnly? StartsOn { get; private set; }
    /// Last day it is shown (UTC date); null shows it until it is switched off.
    public DateOnly? EndsOn { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    private Advertisement()
    {
    }

    public static Advertisement Create(AdvertisementValues values)
    {
        var now = DateTime.UtcNow;
        var ad = new Advertisement { Id = Guid.NewGuid(), CreatedAt = now };
        ad.Update(values);
        ad.UpdatedAt = now;
        return ad;
    }

    public void Update(AdvertisementValues values)
    {
        Advertiser = values.Advertiser;
        Headline = values.Headline;
        ImageUrl = values.ImageUrl;
        LinkUrl = values.LinkUrl;
        CtaLabel = values.CtaLabel;
        DisplayOrder = values.DisplayOrder;
        IsActive = values.IsActive;
        StartsOn = values.StartsOn;
        EndsOn = values.EndsOn;
        UpdatedAt = DateTime.UtcNow;
    }

    public bool IsLiveOn(DateOnly today) =>
        IsActive && (StartsOn is null || StartsOn <= today) && (EndsOn is null || EndsOn >= today);
}

/// Already validated and trimmed (see AdvertisementValidator).
public record AdvertisementValues(
    string Advertiser,
    string Headline,
    string ImageUrl,
    string LinkUrl,
    string? CtaLabel,
    int DisplayOrder,
    bool IsActive,
    DateOnly? StartsOn,
    DateOnly? EndsOn);
