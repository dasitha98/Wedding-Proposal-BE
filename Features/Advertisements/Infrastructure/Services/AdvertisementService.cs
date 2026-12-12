using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Advertisements.Application;
using Wedding_Proposal_BE.Features.Advertisements.Application.DTOs;
using Wedding_Proposal_BE.Features.Advertisements.Application.Interfaces;
using Wedding_Proposal_BE.Features.Advertisements.Domain.Entities;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;
using Wedding_Proposal_BE.Shared.Infrastructure.Storage;

namespace Wedding_Proposal_BE.Features.Advertisements.Infrastructure.Services;

public class AdvertisementService : IAdvertisementService
{
    private const int SniffLength = 12;

    private readonly AppDbContext _dbContext;
    private readonly IObjectStorageService _storage;

    public AdvertisementService(AppDbContext dbContext, IObjectStorageService storage)
    {
        _dbContext = dbContext;
        _storage = storage;
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    public async Task<IReadOnlyList<AdvertisementResponse>> ListLiveAsync()
    {
        var today = Today;
        return await _dbContext.Advertisements
            .AsNoTracking()
            .Where(a => a.IsActive && (a.StartsOn == null || a.StartsOn <= today) && (a.EndsOn == null || a.EndsOn >= today))
            .OrderBy(a => a.DisplayOrder).ThenByDescending(a => a.CreatedAt)
            .Select(a => new AdvertisementResponse(a.Id, a.Advertiser, a.Headline, a.ImageUrl, a.LinkUrl, a.CtaLabel))
            .ToListAsync();
    }

    public async Task<IReadOnlyList<AdminAdvertisementDto>> ListAllAsync()
    {
        var ads = await _dbContext.Advertisements
            .AsNoTracking()
            .OrderBy(a => a.DisplayOrder).ThenByDescending(a => a.CreatedAt)
            .ToListAsync();
        return ads.Select(ToDto).ToList();
    }

    public async Task<Result<AdminAdvertisementDto>> CreateAsync(AdminAdvertisementWriteRequest request)
    {
        var values = AdvertisementValidator.Validate(request);
        if (values.IsFailure) return Result.Failure<AdminAdvertisementDto>(values.Error!, values.ErrorCode);

        var ad = Advertisement.Create(values.Value);
        _dbContext.Advertisements.Add(ad);
        await _dbContext.SaveChangesAsync();
        return Result.Success(ToDto(ad));
    }

    public async Task<Result<AdminAdvertisementDto>> UpdateAsync(Guid id, AdminAdvertisementWriteRequest request)
    {
        var ad = await _dbContext.Advertisements.FirstOrDefaultAsync(a => a.Id == id);
        if (ad is null) return Result.Failure<AdminAdvertisementDto>("This advertisement no longer exists.", "ADVERTISEMENT_NOT_FOUND");

        var values = AdvertisementValidator.Validate(request);
        if (values.IsFailure) return Result.Failure<AdminAdvertisementDto>(values.Error!, values.ErrorCode);

        ad.Update(values.Value);
        await _dbContext.SaveChangesAsync();
        return Result.Success(ToDto(ad));
    }

    public async Task<Result> DeleteAsync(Guid id)
    {
        var ad = await _dbContext.Advertisements.FirstOrDefaultAsync(a => a.Id == id);
        if (ad is null) return Result.Failure("This advertisement no longer exists.", "ADVERTISEMENT_NOT_FOUND");

        _dbContext.Advertisements.Remove(ad);
        await _dbContext.SaveChangesAsync();
        return Result.Success();
    }

    public async Task<Result<AdvertisementImageResponse>> UploadImageAsync(AdvertisementImageUpload upload)
    {
        if (upload.Length == 0) return Result.Failure<AdvertisementImageResponse>("The file is empty.", "EMPTY_FILE");
        if (upload.Length > AdvertisementValidator.MaxImageBytes)
            return Result.Failure<AdvertisementImageResponse>("Images must be 5MB or smaller.", "FILE_TOO_LARGE");

        // Buffered, so the real type can be read from the first bytes and the size is the real one.
        using var buffer = new MemoryStream();
        await upload.Content.CopyToAsync(buffer);
        if (buffer.Length > AdvertisementValidator.MaxImageBytes)
            return Result.Failure<AdvertisementImageResponse>("Images must be 5MB or smaller.", "FILE_TOO_LARGE");

        var contentType = AdvertisementValidator.DetectImageType(buffer.GetBuffer().AsSpan(0, (int)Math.Min(buffer.Length, SniffLength)));
        if (contentType is null)
            return Result.Failure<AdvertisementImageResponse>("Only JPG, PNG or WebP images are allowed.", "UNSUPPORTED_FILE_TYPE");

        var extension = contentType switch { "image/png" => ".png", "image/webp" => ".webp", _ => ".jpg" };
        buffer.Position = 0;
        var url = await _storage.UploadAsync(buffer, $"advertisements/{Guid.NewGuid()}{extension}", contentType);
        return Result.Success(new AdvertisementImageResponse(url));
    }

    private static AdminAdvertisementDto ToDto(Advertisement a)
    {
        var today = Today;
        var status = !a.IsActive ? "paused"
            : a.StartsOn > today ? "scheduled"
            : a.EndsOn < today ? "ended"
            : "live";
        return new AdminAdvertisementDto(a.Id, a.Advertiser, a.Headline, a.ImageUrl, a.LinkUrl, a.CtaLabel,
            a.DisplayOrder, a.IsActive, a.StartsOn, a.EndsOn, status, a.CreatedAt, a.UpdatedAt);
    }
}
