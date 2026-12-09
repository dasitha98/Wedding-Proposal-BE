using Wedding_Proposal_BE.Features.Admin.Application.DTOs;
using Wedding_Proposal_BE.Features.Safety.Domain.Entities;
using Wedding_Proposal_BE.Shared.Common;

namespace Wedding_Proposal_BE.Features.Admin.Application.Interfaces;

public interface IAdminReportService
{
    Task<Result<AdminPagedResponse<AdminReportDto>>> ListAsync(ReportStatus? status, string? search, int page, int pageSize);

    Task<Result<AdminReportDto>> GetByIdAsync(Guid id);

    Task<Result<AdminReportDto>> UpdateAsync(Guid id, Guid reviewerUserId, AdminUpdateReportRequest request);

    Task<Result> DeleteAsync(Guid id);
}

public interface IAdminAuditLogService
{
    Task<Result<AdminPagedResponse<AdminAuditLogDto>>> ListAsync(string? search, int page, int pageSize);
}
