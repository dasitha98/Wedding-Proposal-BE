namespace Wedding_Proposal_BE.Features.Admin.Domain.Entities;

/// Append-only record of one successful admin change (see AdminAuditFilter). The actor's email
/// and the target's label are snapshotted so the entry stays readable after either is deleted.
public class AdminAuditLog
{
    public const int MaxDetailsLength = 4000;

    public Guid Id { get; private set; }
    public Guid ActorUserId { get; private set; }
    public string ActorEmail { get; private set; } = string.Empty;

    /// "{Controller}.{Action}", e.g. "AdminUsers.Update".
    public string Action { get; private set; } = string.Empty;
    public string HttpMethod { get; private set; } = string.Empty;
    public string Path { get; private set; } = string.Empty;
    public Guid? EntityId { get; private set; }
    public string? TargetLabel { get; private set; }

    /// The request body as JSON, with password fields redacted.
    public string? Details { get; private set; }
    public string? IpAddress { get; private set; }
    public DateTime CreatedAt { get; private set; }

    private AdminAuditLog()
    {
    }

    public static AdminAuditLog Create(
        Guid actorUserId, string actorEmail, string action, string httpMethod, string path,
        Guid? entityId, string? targetLabel, string? details, string? ipAddress) => new()
    {
        Id = Guid.NewGuid(),
        ActorUserId = actorUserId,
        ActorEmail = actorEmail,
        Action = action,
        HttpMethod = httpMethod,
        Path = path,
        EntityId = entityId,
        TargetLabel = targetLabel,
        Details = details is { Length: > MaxDetailsLength } ? details[..MaxDetailsLength] : details,
        IpAddress = ipAddress,
        CreatedAt = DateTime.UtcNow
    };
}
