namespace Wedding_Proposal_BE.Features.Advertisements.Application.DTOs;

/// What members see: only live ads, only what the card needs.
public record AdvertisementResponse(Guid Id, string Advertiser, string Headline, string ImageUrl, string LinkUrl, string? CtaLabel);

public record AdminAdvertisementDto(
    Guid Id,
    string Advertiser,
    string Headline,
    string ImageUrl,
    string LinkUrl,
    string? CtaLabel,
    int DisplayOrder,
    bool IsActive,
    DateOnly? StartsOn,
    DateOnly? EndsOn,
    /// "live", "scheduled", "ended" or "paused", as of today (UTC).
    string Status,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public class AdminAdvertisementWriteRequest
{
    public string? Advertiser { get; set; }
    public string? Headline { get; set; }
    public string? ImageUrl { get; set; }
    public string? LinkUrl { get; set; }
    public string? CtaLabel { get; set; }
    public int DisplayOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public DateOnly? StartsOn { get; set; }
    public DateOnly? EndsOn { get; set; }
}

public record AdvertisementImageUpload(Stream Content, long Length);

public record AdvertisementImageResponse(string Url);
