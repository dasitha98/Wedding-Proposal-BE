using Wedding_Proposal_BE.Features.Advertisements.Application.DTOs;
using Wedding_Proposal_BE.Features.Advertisements.Domain.Entities;
using Wedding_Proposal_BE.Shared.Common;

namespace Wedding_Proposal_BE.Features.Advertisements.Application;

public static class AdvertisementValidator
{
    public const long MaxImageBytes = 5 * 1024 * 1024;

    public static Result<AdvertisementValues> Validate(AdminAdvertisementWriteRequest request)
    {
        var advertiser = request.Advertiser?.Trim() ?? string.Empty;
        var headline = request.Headline?.Trim() ?? string.Empty;
        var imageUrl = request.ImageUrl?.Trim() ?? string.Empty;
        var linkUrl = request.LinkUrl?.Trim() ?? string.Empty;
        var ctaLabel = string.IsNullOrWhiteSpace(request.CtaLabel) ? null : request.CtaLabel.Trim();

        string? error =
            advertiser.Length == 0 ? "Enter the advertiser's name." :
            advertiser.Length > Advertisement.MaxAdvertiserLength ? $"The advertiser's name can be at most {Advertisement.MaxAdvertiserLength} characters." :
            headline.Length == 0 ? "Enter a headline." :
            headline.Length > Advertisement.MaxHeadlineLength ? $"The headline can be at most {Advertisement.MaxHeadlineLength} characters." :
            imageUrl.Length == 0 ? "Add an image." :
            !IsWebUrl(imageUrl) ? "The image must be an http or https address." :
            !IsWebUrl(linkUrl) ? "Enter the web address the ad opens, starting with https://." :
            ctaLabel?.Length > Advertisement.MaxCtaLabelLength ? $"The button text can be at most {Advertisement.MaxCtaLabelLength} characters." :
            request.StartsOn is { } start && request.EndsOn is { } end && end < start ? "The end date can't be before the start date." :
            null;

        return error is null
            ? Result.Success(new AdvertisementValues(advertiser, headline, imageUrl, linkUrl, ctaLabel,
                request.DisplayOrder, request.IsActive, request.StartsOn, request.EndsOn))
            : Result.Failure<AdvertisementValues>(error, "VALIDATION_ERROR");
    }

    /// Only http(s): a javascript: or data: link would run in members' browsers when clicked.
    private static bool IsWebUrl(string value) =>
        value.Length <= Advertisement.MaxUrlLength
        && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    /// JPEG, PNG or WebP, read from the file's first bytes rather than its claimed type.
    public static string? DetectImageType(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF) return "image/jpeg";
        if (head.Length >= 8 && head[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "image/png";
        if (head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8)) return "image/webp";
        return null;
    }
}
