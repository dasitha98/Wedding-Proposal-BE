namespace Wedding_Proposal_BE.Features.Safety.Domain.Entities;

public enum ReportReason
{
    FakeProfile,
    InappropriateContent,
    Harassment,
    Spam,
    Scam,
    Underage,
    Other
}

public enum ReportStatus
{
    Open,
    Resolved,
    Dismissed
}

/// A user's report against another user's profile, optionally pointing at one message they
/// received. Names and the message text are snapshotted at report time so the moderation
/// record still makes sense after the message or the account is deleted.
public class Report
{
    public const int MaxDetailsLength = 1000;
    public const int MaxNoteLength = 1000;

    public Guid Id { get; private set; }
    public Guid ReporterUserId { get; private set; }
    public Guid ReportedUserId { get; private set; }
    public Guid ReportedProfileId { get; private set; }
    public string ReportedName { get; private set; } = string.Empty;
    public Guid? MessageId { get; private set; }
    public string? MessageText { get; private set; }
    public ReportReason Reason { get; private set; }
    public string? Details { get; private set; }
    public ReportStatus Status { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? ReviewedAt { get; private set; }
    public Guid? ReviewedByUserId { get; private set; }
    public string? ResolutionNote { get; private set; }

    private Report()
    {
    }

    public static Report Create(
        Guid reporterUserId, Guid reportedUserId, Guid reportedProfileId, string reportedName,
        ReportReason reason, string? details, Guid? messageId, string? messageText) => new()
    {
        Id = Guid.NewGuid(),
        ReporterUserId = reporterUserId,
        ReportedUserId = reportedUserId,
        ReportedProfileId = reportedProfileId,
        ReportedName = reportedName,
        Reason = reason,
        Details = details,
        MessageId = messageId,
        MessageText = messageText,
        Status = ReportStatus.Open,
        CreatedAt = DateTime.UtcNow
    };

    public void Review(ReportStatus status, Guid reviewerUserId, string? note)
    {
        Status = status;
        ResolutionNote = note;
        // Re-opening clears the review stamp so the queue shows it as untouched again.
        ReviewedAt = status == ReportStatus.Open ? null : DateTime.UtcNow;
        ReviewedByUserId = status == ReportStatus.Open ? null : reviewerUserId;
    }
}
