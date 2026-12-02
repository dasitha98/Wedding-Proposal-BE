using Wedding_Proposal_BE.Features.Users.Application.DTOs;
using Wedding_Proposal_BE.Shared.Common;

namespace Wedding_Proposal_BE.Features.Users.Application.Interfaces;

public interface IUserService
{
    Task<Result<UserResponse>> GetByIdAsync(Guid userId);

    /// Permanently deletes the caller's own account and everything it owns.
    Task<Result> DeleteAccountAsync(Guid userId, string? password);
}
