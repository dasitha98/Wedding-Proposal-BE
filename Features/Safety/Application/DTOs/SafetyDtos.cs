using Wedding_Proposal_BE.Features.Profiles.Application.DTOs;
using Wedding_Proposal_BE.Features.Safety.Domain.Entities;

namespace Wedding_Proposal_BE.Features.Safety.Application.DTOs;

public record BlockedProfileResponse(ProfileSummaryResponse Profile, DateTime BlockedAt);

public class CreateReportRequest
{
    public Guid ProfileId { get; set; }
    public ReportReason Reason { get; set; }
    public string? Details { get; set; }

    /// Optional: a specific message the reported user sent to the reporter.
    public Guid? MessageId { get; set; }

    /// Also block the reported user in the same step (the usual "report and block").
    public bool Block { get; set; }
}

public record ReportResponse(Guid Id, ReportStatus Status, DateTime CreatedAt, bool Blocked);
