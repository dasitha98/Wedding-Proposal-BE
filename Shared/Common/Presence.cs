using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;

namespace Wedding_Proposal_BE.Shared.Common;

/// Online / last-seen presentation, derived from ApplicationUser.LastActiveAt (stamped by
/// LastActiveTrackingMiddleware on every authenticated request, throttled to once a minute).
public static class Presence
{
    /// Someone counts as "online" if they made an authenticated request this recently. Must
    /// stay comfortably larger than the middleware's write throttle.
    public static readonly TimeSpan OnlineWindow = TimeSpan.FromMinutes(5);

    public static bool IsOnline(DateTime? lastActiveAt) =>
        lastActiveAt is { } at && DateTime.UtcNow - at <= OnlineWindow;

    public static string Label(DateTime? lastActiveAt)
    {
        if (lastActiveAt is not { } at) return "Offline";

        var elapsed = DateTime.UtcNow - at;
        if (elapsed <= OnlineWindow) return "Online now";
        if (elapsed < TimeSpan.FromHours(1)) return $"Active {(int)elapsed.TotalMinutes}m ago";
        if (elapsed < TimeSpan.FromDays(1)) return $"Active {(int)elapsed.TotalHours}h ago";
        if (elapsed < TimeSpan.FromDays(30)) return $"Active {(int)elapsed.TotalDays}d ago";
        return "Active over a month ago";
    }

    /// Batch lookup so list endpoints don't query once per row.
    public static async Task<Dictionary<Guid, DateTime?>> LastActiveByUserAsync(AppDbContext dbContext, IEnumerable<Guid> userIds)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0) return [];

        return await dbContext.Users
            .Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.LastActiveAt);
    }
}
