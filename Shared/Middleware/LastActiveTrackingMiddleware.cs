using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;

namespace Wedding_Proposal_BE.Shared.Middleware;

/// Stamps ApplicationUser.LastActiveAt on authenticated requests, throttled so a busy user
/// doesn't cause a write on every single call (Middleware Pipeline Pattern).
public class LastActiveTrackingMiddleware
{
    // Kept well under Presence.OnlineWindow (5 min) so "Online now" stays accurate.
    private static readonly TimeSpan Throttle = TimeSpan.FromMinutes(1);

    private readonly RequestDelegate _next;
    private readonly ILogger<LastActiveTrackingMiddleware> _logger;

    public LastActiveTrackingMiddleware(RequestDelegate next, ILogger<LastActiveTrackingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, AppDbContext dbContext)
    {
        await _next(context);

        if (context.User.Identity?.IsAuthenticated != true) return;

        var subject = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(subject, out var userId)) return;

        try
        {
            var staleBefore = DateTime.UtcNow - Throttle;
            var now = DateTime.UtcNow;
            if (dbContext.Database.IsRelational())
            {
                await dbContext.Users
                    .Where(u => u.Id == userId && (u.LastActiveAt == null || u.LastActiveAt < staleBefore))
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.LastActiveAt, now));
            }
            else
            {
                // The in-memory provider (dev without Postgres, integration tests) has no
                // ExecuteUpdate — without this fallback presence never updated there at all.
                var user = await dbContext.Users.FirstOrDefaultAsync(u => u.Id == userId);
                if (user is not null && (user.LastActiveAt == null || user.LastActiveAt < staleBefore))
                {
                    dbContext.Entry(user).Property(u => u.LastActiveAt).CurrentValue = now;
                    await dbContext.SaveChangesAsync();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to record last-active timestamp for user {UserId}", userId);
        }
    }
}
