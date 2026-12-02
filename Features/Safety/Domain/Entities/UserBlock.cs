namespace Wedding_Proposal_BE.Features.Safety.Domain.Entities;

/// BlockerUserId has blocked BlockedUserId. Keyed by account ids (like connection requests),
/// and enforced in both directions: neither side can see, request, save or message the other.
public class UserBlock
{
    public Guid Id { get; private set; }
    public Guid BlockerUserId { get; private set; }
    public Guid BlockedUserId { get; private set; }
    public DateTime CreatedAt { get; private set; }

    private UserBlock()
    {
    }

    public static UserBlock Create(Guid blockerUserId, Guid blockedUserId) => new()
    {
        Id = Guid.NewGuid(),
        BlockerUserId = blockerUserId,
        BlockedUserId = blockedUserId,
        CreatedAt = DateTime.UtcNow
    };
}
