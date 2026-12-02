using Wedding_Proposal_BE.Features.Safety.Application.DTOs;
using Wedding_Proposal_BE.Shared.Common;

namespace Wedding_Proposal_BE.Features.Safety.Application.Interfaces;

public interface IBlockService
{
    Task<Result<IReadOnlyList<BlockedProfileResponse>>> GetBlockedAsync(Guid userId);

    /// profileId identifies the other user's Profile, like every other user-facing endpoint.
    Task<Result> BlockAsync(Guid userId, Guid profileId);

    Task<Result> UnblockAsync(Guid userId, Guid profileId);
}

public interface IReportService
{
    Task<Result<ReportResponse>> CreateAsync(Guid reporterUserId, CreateReportRequest request);
}
