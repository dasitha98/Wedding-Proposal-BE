using Wedding_Proposal_BE.Features.Safety.Domain.Entities;

namespace Wedding_Proposal_BE.Features.Admin.Application.DTOs;

/// Reporter/reported emails are null once that account has been deleted (the report keeps
/// its snapshotted ReportedName either way).
public record AdminReportDto(
    Guid Id,
    Guid ReporterUserId,
    string ReporterName,
    string? ReporterEmail,
    Guid ReportedUserId,
    string ReportedName,
    string? ReportedEmail,
    Guid ReportedProfileId,
    bool ReportedAccountExists,
    bool ReportedIsLockedOut,
    int ReportsAgainstUserCount,
    ReportReason Reason,
    string? Details,
    Guid? MessageId,
    string? MessageText,
    ReportStatus Status,
    DateTime CreatedAt,
    DateTime? ReviewedAt,
    string? ReviewedByName,
    string? ResolutionNote);

public class AdminReportListRequest : AdminListRequest
{
    /// open | resolved | dismissed; omitted = all.
    public ReportStatus? Status { get; set; }
}

public class AdminUpdateReportRequest
{
    public ReportStatus Status { get; set; }
    public string? Note { get; set; }

    /// Also suspend the reported account (locks it and ends its sessions).
    public bool SuspendUser { get; set; }
}

public record AdminAuditLogDto(
    Guid Id,
    Guid ActorUserId,
    string ActorEmail,
    string Action,
    string HttpMethod,
    string Path,
    Guid? EntityId,
    string? TargetLabel,
    string? Details,
    string? IpAddress,
    DateTime CreatedAt);
