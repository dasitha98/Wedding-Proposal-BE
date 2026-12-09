using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Admin.Application.DTOs;
using Wedding_Proposal_BE.Features.Admin.Application.Interfaces;
using Wedding_Proposal_BE.Features.Safety.Domain.Entities;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;

namespace Wedding_Proposal_BE.Features.Admin.Infrastructure.Services;

public class AdminReportService : IAdminReportService
{
    private readonly AppDbContext _dbContext;
    private readonly IAdminUserService _adminUserService;

    public AdminReportService(AppDbContext dbContext, IAdminUserService adminUserService)
    {
        _dbContext = dbContext;
        _adminUserService = adminUserService;
    }

    public async Task<Result<AdminPagedResponse<AdminReportDto>>> ListAsync(ReportStatus? status, string? search, int page, int pageSize)
    {
        var query = _dbContext.Reports.AsQueryable();
        if (status is { } s)
        {
            query = query.Where(r => r.Status == s);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            var matchingUserIds = _dbContext.Users
                .Where(u => (u.Email ?? string.Empty).ToLower().Contains(term) ||
                            (u.FirstName + " " + u.LastName).ToLower().Contains(term))
                .Select(u => u.Id);
            query = query.Where(r =>
                r.ReportedName.ToLower().Contains(term) ||
                matchingUserIds.Contains(r.ReporterUserId) ||
                matchingUserIds.Contains(r.ReportedUserId));
        }

        // Open reports first (the moderation queue), newest first within each status.
        query = query.OrderBy(r => r.Status == ReportStatus.Open ? 0 : 1).ThenByDescending(r => r.CreatedAt);

        var paged = await AdminPaging.ToPagedAsync(query, page, pageSize, r => r);
        var dtos = await ToDtosAsync(paged.Items);
        return Result.Success(new AdminPagedResponse<AdminReportDto>(dtos, paged.TotalCount, paged.TotalPages, paged.Page, paged.PageSize));
    }

    public async Task<Result<AdminReportDto>> GetByIdAsync(Guid id)
    {
        var report = await _dbContext.Reports.FirstOrDefaultAsync(r => r.Id == id);
        if (report is null)
        {
            return Result.Failure<AdminReportDto>("Report not found.", "REPORT_NOT_FOUND");
        }

        return Result.Success((await ToDtosAsync([report]))[0]);
    }

    public async Task<Result<AdminReportDto>> UpdateAsync(Guid id, Guid reviewerUserId, AdminUpdateReportRequest request)
    {
        if (!Enum.IsDefined(request.Status))
        {
            return Result.Failure<AdminReportDto>("Unknown report status.", "VALIDATION_ERROR");
        }

        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (note is { Length: > Report.MaxNoteLength })
        {
            return Result.Failure<AdminReportDto>($"The note can be at most {Report.MaxNoteLength} characters.", "VALIDATION_ERROR");
        }

        var report = await _dbContext.Reports.FirstOrDefaultAsync(r => r.Id == id);
        if (report is null)
        {
            return Result.Failure<AdminReportDto>("Report not found.", "REPORT_NOT_FOUND");
        }

        if (request.SuspendUser)
        {
            if (report.ReportedUserId == reviewerUserId)
            {
                return Result.Failure<AdminReportDto>("You cannot suspend your own account.", "INVALID_TARGET");
            }

            // Same path as suspending from the Users page: locks the account and revokes its sessions.
            var suspend = await _adminUserService.UpdateAsync(reviewerUserId, report.ReportedUserId, new AdminUpdateUserRequest { IsLockedOut = true });
            if (suspend.IsFailure && suspend.ErrorCode != "USER_NOT_FOUND")
            {
                return Result.Failure<AdminReportDto>(suspend.Error!, suspend.ErrorCode);
            }
        }

        report.Review(request.Status, reviewerUserId, note);
        await _dbContext.SaveChangesAsync();

        return Result.Success((await ToDtosAsync([report]))[0]);
    }

    public async Task<Result> DeleteAsync(Guid id)
    {
        var report = await _dbContext.Reports.FirstOrDefaultAsync(r => r.Id == id);
        if (report is null)
        {
            return Result.Failure("Report not found.", "REPORT_NOT_FOUND");
        }

        _dbContext.Reports.Remove(report);
        await _dbContext.SaveChangesAsync();
        return Result.Success();
    }

    private async Task<List<AdminReportDto>> ToDtosAsync(IReadOnlyList<Report> reports)
    {
        var userIds = reports
            .SelectMany(r => new[] { r.ReporterUserId, r.ReportedUserId, r.ReviewedByUserId ?? Guid.Empty })
            .Where(g => g != Guid.Empty)
            .Distinct()
            .ToList();
        var now = DateTimeOffset.UtcNow;
        var users = await _dbContext.Users
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email, u.LockoutEnabled, u.LockoutEnd })
            .ToDictionaryAsync(u => u.Id);

        var reportedIds = reports.Select(r => r.ReportedUserId).Distinct().ToList();
        var counts = await _dbContext.Reports
            .Where(r => reportedIds.Contains(r.ReportedUserId))
            .GroupBy(r => r.ReportedUserId)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.UserId, x => x.Count);

        string NameOf(Guid userId, string fallback) =>
            users.TryGetValue(userId, out var u) ? $"{u.FirstName} {u.LastName}".Trim() : fallback;

        return reports.Select(r =>
        {
            users.TryGetValue(r.ReportedUserId, out var reported);
            return new AdminReportDto(
                r.Id,
                r.ReporterUserId,
                NameOf(r.ReporterUserId, "Deleted account"),
                users.TryGetValue(r.ReporterUserId, out var reporter) ? reporter.Email : null,
                r.ReportedUserId,
                r.ReportedName,
                reported?.Email,
                r.ReportedProfileId,
                reported is not null,
                reported is not null && reported.LockoutEnabled && reported.LockoutEnd > now,
                counts.GetValueOrDefault(r.ReportedUserId),
                r.Reason,
                r.Details,
                r.MessageId,
                r.MessageText,
                r.Status,
                r.CreatedAt,
                r.ReviewedAt,
                r.ReviewedByUserId is { } reviewerId ? NameOf(reviewerId, "Deleted admin") : null,
                r.ResolutionNote);
        }).ToList();
    }
}

public class AdminAuditLogService : IAdminAuditLogService
{
    private readonly AppDbContext _dbContext;

    public AdminAuditLogService(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<Result<AdminPagedResponse<AdminAuditLogDto>>> ListAsync(string? search, int page, int pageSize)
    {
        var query = _dbContext.AdminAuditLogs.AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(l =>
                l.ActorEmail.ToLower().Contains(term) ||
                l.Action.ToLower().Contains(term) ||
                (l.TargetLabel ?? string.Empty).ToLower().Contains(term));
        }

        query = query.OrderByDescending(l => l.CreatedAt);

        var paged = await AdminPaging.ToPagedAsync(query, page, pageSize, l => new AdminAuditLogDto(
            l.Id, l.ActorUserId, l.ActorEmail, l.Action, l.HttpMethod, l.Path, l.EntityId, l.TargetLabel, l.Details, l.IpAddress, l.CreatedAt));
        return Result.Success(paged);
    }
}
