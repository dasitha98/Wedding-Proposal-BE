using Wedding_Proposal_BE.Features.Profiles.Application.DTOs;

namespace Wedding_Proposal_BE.Features.Messages.Application.DTOs;

/// IsRead: for a message you sent, whether the other party has opened the conversation since
/// (read ticks). Messages you received are always true — fetching the thread reads them.
public record MessageResponse(Guid Id, string Text, Guid SenderUserId, DateTime SentAt, bool IsRead);

/// One page of a conversation, oldest first. Without a cursor it is the newest page; pass the
/// oldest loaded message's id as `before` to load the page before it, while HasMore is true.
public record ConversationThreadResponse(
    IReadOnlyList<MessageResponse> Messages,
    bool HasMore,
    bool IsOtherPartyOnline,
    string OtherPartyLastActiveLabel,
    DateTime? OtherPartyLastReadAt);

public record ConversationSummaryResponse(
    Guid ProfileId,
    ProfileSummaryResponse OtherParty,
    string? LastMessageText,
    DateTime? LastMessageAt,
    bool IsLastMessageMine,
    /// Only meaningful when IsLastMessageMine: has the other party read it yet.
    bool IsLastMessageRead,
    int UnreadCount,
    /// The viewer isn't subscribed: LastMessageText is withheld and the thread won't open.
    bool IsLocked);

public class SendMessageRequest
{
    public string Text { get; set; } = string.Empty;
}

public class ConversationPageRequest
{
    public Guid? Before { get; set; }
    public int Limit { get; set; } = 30;
}
