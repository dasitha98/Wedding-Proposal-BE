using Wedding_Proposal_BE.Features.Advertisements.Application.DTOs;
using Wedding_Proposal_BE.Shared.Common;

namespace Wedding_Proposal_BE.Features.Advertisements.Application.Interfaces;

public interface IAdvertisementService
{
    /// Active ads whose dates include today, in display order.
    Task<IReadOnlyList<AdvertisementResponse>> ListLiveAsync();

    Task<IReadOnlyList<AdminAdvertisementDto>> ListAllAsync();
    Task<Result<AdminAdvertisementDto>> CreateAsync(AdminAdvertisementWriteRequest request);
    Task<Result<AdminAdvertisementDto>> UpdateAsync(Guid id, AdminAdvertisementWriteRequest request);
    Task<Result> DeleteAsync(Guid id);
    Task<Result<AdvertisementImageResponse>> UploadImageAsync(AdvertisementImageUpload upload);
}
