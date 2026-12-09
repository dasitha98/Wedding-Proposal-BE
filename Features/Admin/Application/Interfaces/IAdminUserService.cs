using Wedding_Proposal_BE.Features.Admin.Application.DTOs;
using Wedding_Proposal_BE.Shared.Common;

namespace Wedding_Proposal_BE.Features.Admin.Application.Interfaces;

public interface IAdminUserService
{
    Task<Result<AdminPagedResponse<AdminUserDto>>> ListAsync(string? search, int page, int pageSize);
    Task<Result<AdminUserDto>> GetByIdAsync(Guid id);
    /// actorId is the signed-in admin; the role hierarchy (who may touch admin accounts and
    /// grant admin roles) is enforced against it.
    Task<Result<AdminUserDto>> CreateAsync(Guid actorId, AdminCreateUserRequest request);
    Task<Result<AdminUserDto>> UpdateAsync(Guid actorId, Guid id, AdminUpdateUserRequest request);
    Task<Result> DeleteAsync(Guid actorId, Guid id);
}
