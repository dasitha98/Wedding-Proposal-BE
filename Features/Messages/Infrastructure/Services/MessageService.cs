using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Messages.Application.DTOs;
using Wedding_Proposal_BE.Features.Messages.Application.Interfaces;
using Wedding_Proposal_BE.Features.Messages.Domain.Entities;
using Wedding_Proposal_BE.Features.Profiles.Application;
using Wedding_Proposal_BE.Features.Profiles.Domain.Enums;
using Wedding_Proposal_BE.Features.Safety.Application;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;

namespace Wedding_Proposal_BE.Features.Messages.Infrastructure.Services;

/// Reads Profiles/ProfileConnectionRequests directly off the shared AppDbContext (no
/// cross-feature service dependency) to resolve the profileId route param to a user and to
/// enforce the connect-before-chat rule the FE only enforces cosmetically today.
public class MessageService : IMessageService
{
    private const int MaxMessageLength = 2000;
    public const int DefaultPageSize = 30;
    public const int MaxPageSize = 100;
    public const string SubscriptionRequiredCode = "SUBSCRIPTION_REQUIRED";
    private const string SubscriptionRequiredMessage = "Subscribe to read and send messages.";

    private readonly AppDbContext _dbContext;

    public MessageService(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<Result<ConversationThreadResponse>> GetConversationAsync(Guid currentUserId, Guid profileId, Guid? before, int limit)
    {
        limit = limit <= 0 ? DefaultPageSize : Math.Min(limit, MaxPageSize);

        var resolved = await ResolveConversationAsync(currentUserId, profileId, createIfMissing: false);
        if (resolved.IsFailure)
        {
            return Result.Failure<ConversationThreadResponse>(resolved.Error!, resolved.ErrorCode);
        }

        var (conversation, otherUserId) = resolved.Value;
        var otherLastActiveAt = await _dbContext.Users.Where(u => u.Id == otherUserId).Select(u => u.LastActiveAt).FirstOrDefaultAsync();

        if (conversation is null)
        {
            // No conversation yet (nobody has sent a first message) — an empty thread, not an error.
            return Result.Success(new ConversationThreadResponse(
                [], false, Presence.IsOnline(otherLastActiveAt), Presence.Label(otherLastActiveAt), null));
        }

        var query = _dbContext.Messages.Where(m => m.ConversationId == conversation.Id);
        if (before is { } cursorId)
        {
            var cursor = await query.Where(m => m.Id == cursorId).Select(m => (DateTime?)m.SentAt).FirstOrDefaultAsync();
            if (cursor is null)
            {
                return Result.Failure<ConversationThreadResponse>("That message could not be found.", "MESSAGE_NOT_FOUND");
            }

            query = query.Where(m => m.SentAt < cursor.Value);
        }

        // Newest `limit` (+1 to learn whether an older page exists), returned oldest first.
        var page = await query.OrderByDescending(m => m.SentAt).Take(limit + 1).ToListAsync();
        var hasMore = page.Count > limit;
        page = page.Take(limit).OrderBy(m => m.SentAt).ToList();

        // Opening the latest page is what "reading" the conversation means; loading older
        // history doesn't move the read marker.
        if (before is null)
        {
            conversation.MarkReadFor(currentUserId);
            await _dbContext.SaveChangesAsync();
        }

        var otherLastReadAt = conversation.LastReadAtFor(otherUserId);
        var messages = page
            .Select(m => ToResponse(m, currentUserId, otherLastReadAt))
            .ToList();

        return Result.Success(new ConversationThreadResponse(
            messages, hasMore, Presence.IsOnline(otherLastActiveAt), Presence.Label(otherLastActiveAt), otherLastReadAt));
    }

    public async Task<Result<IReadOnlyList<ConversationSummaryResponse>>> GetConversationsAsync(Guid currentUserId)
    {
        var blocked = await _dbContext.BlockedPeerIdsAsync(currentUserId);
        // Unpaid members still see who wrote to them (a reason to subscribe), never what.
        var isLocked = !await _dbContext.IsPaidAsync(currentUserId);
        var conversations = await _dbContext.Conversations
            .Where(c => c.UserAId == currentUserId || c.UserBId == currentUserId)
            .ToListAsync();

        var otherUserIds = conversations.Select(c => c.UserAId == currentUserId ? c.UserBId : c.UserAId).ToList();
        var lastActive = await Presence.LastActiveByUserAsync(_dbContext, otherUserIds);

        var summaries = new List<ConversationSummaryResponse>();
        foreach (var conversation in conversations)
        {
            var otherUserId = conversation.UserAId == currentUserId ? conversation.UserBId : conversation.UserAId;
            if (blocked.Contains(otherUserId)) continue;

            var lastMessage = await _dbContext.Messages
                .Where(m => m.ConversationId == conversation.Id)
                .OrderByDescending(m => m.SentAt)
                .FirstOrDefaultAsync();
            if (lastMessage is null) continue;

            var otherProfile = await _dbContext.Profiles
                .Include(p => p.Photos)
                .FirstOrDefaultAsync(p => p.UserId == otherUserId);
            if (otherProfile is null) continue;

            var lastReadAt = conversation.LastReadAtFor(currentUserId);
            var unreadCount = await _dbContext.Messages.CountAsync(m =>
                m.ConversationId == conversation.Id &&
                m.SenderUserId != currentUserId &&
                (lastReadAt == null || m.SentAt > lastReadAt));

            var otherLastReadAt = conversation.LastReadAtFor(otherUserId);
            summaries.Add(new ConversationSummaryResponse(
                otherProfile.Id,
                ProfileSummaryMapper.ToSummary(otherProfile, lastActive.GetValueOrDefault(otherUserId)),
                isLocked ? null : lastMessage.Text,
                lastMessage.SentAt,
                lastMessage.SenderUserId == currentUserId,
                otherLastReadAt is { } read && read >= lastMessage.SentAt,
                unreadCount,
                isLocked));
        }

        return Result.Success<IReadOnlyList<ConversationSummaryResponse>>(
            summaries.OrderByDescending(s => s.LastMessageAt).ToList());
    }

    public async Task<Result<MessageResponse>> SendMessageAsync(Guid currentUserId, Guid profileId, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Result.Failure<MessageResponse>("Message text cannot be empty.", "EMPTY_MESSAGE");
        }

        if (text.Trim().Length > MaxMessageLength)
        {
            return Result.Failure<MessageResponse>($"Messages can be at most {MaxMessageLength} characters.", "MESSAGE_TOO_LONG");
        }

        var resolved = await ResolveConversationAsync(currentUserId, profileId, createIfMissing: true);
        if (resolved.IsFailure)
        {
            return Result.Failure<MessageResponse>(resolved.Error!, resolved.ErrorCode);
        }

        var conversation = resolved.Value.Conversation!;
        var message = Message.Create(conversation.Id, currentUserId, text.Trim());
        _dbContext.Messages.Add(message);
        await _dbContext.SaveChangesAsync();

        return Result.Success(ToResponse(message, currentUserId, conversation.LastReadAtFor(resolved.Value.OtherUserId)));
    }

    private static MessageResponse ToResponse(Message message, Guid currentUserId, DateTime? otherLastReadAt) => new(
        message.Id,
        message.Text,
        message.SenderUserId,
        message.SentAt,
        message.SenderUserId != currentUserId || (otherLastReadAt is { } read && read >= message.SentAt));

    private async Task<Result<(Conversation? Conversation, Guid OtherUserId)>> ResolveConversationAsync(
        Guid currentUserId, Guid profileId, bool createIfMissing)
    {
        var otherProfile = await _dbContext.Profiles.FirstOrDefaultAsync(p => p.Id == profileId);
        if (otherProfile is null)
        {
            return Result.Failure<(Conversation?, Guid)>("This profile could not be found.", "PROFILE_NOT_FOUND");
        }

        var otherUserId = otherProfile.UserId;

        // A block in either direction closes the conversation for both sides — reading too.
        if (await _dbContext.GetBlockErrorAsync(currentUserId, otherUserId) is { } blockError)
        {
            return Result.Failure<(Conversation?, Guid)>(blockError.Message, blockError.Code);
        }

        // Messaging (reading and sending) is a paid feature — ProfileAccessPolicy's Messaging
        // rule: paid AND connected. The connection half is checked below for sending.
        if (!await _dbContext.IsPaidAsync(currentUserId))
        {
            return Result.Failure<(Conversation?, Guid)>(SubscriptionRequiredMessage, SubscriptionRequiredCode);
        }

        var (userAId, userBId) = currentUserId.CompareTo(otherUserId) <= 0
            ? (currentUserId, otherUserId)
            : (otherUserId, currentUserId);

        var existing = await _dbContext.Conversations
            .FirstOrDefaultAsync(c => c.UserAId == userAId && c.UserBId == userBId);

        // Reading an existing thread stays allowed, but sending (createIfMissing) always
        // re-checks the connection — otherwise a declined/removed connection could keep
        // messaging forever once a conversation row existed.
        if (!createIfMissing)
        {
            return Result.Success<(Conversation?, Guid)>((existing, otherUserId));
        }

        var isConnected = await _dbContext.ProfileConnectionRequests.AnyAsync(r =>
            r.Status == ConnectionStatus.Accepted &&
            ((r.RequesterUserId == currentUserId && r.TargetUserId == otherUserId) ||
             (r.RequesterUserId == otherUserId && r.TargetUserId == currentUserId)));

        if (!isConnected)
        {
            return Result.Failure<(Conversation?, Guid)>("You can only message profiles you're connected with.", "NOT_CONNECTED");
        }

        if (existing is not null)
        {
            return Result.Success<(Conversation?, Guid)>((existing, otherUserId));
        }

        var conversation = Conversation.Create(currentUserId, otherUserId);
        _dbContext.Conversations.Add(conversation);
        await _dbContext.SaveChangesAsync();

        return Result.Success<(Conversation?, Guid)>((conversation, otherUserId));
    }
}
