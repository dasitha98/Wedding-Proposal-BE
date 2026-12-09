using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Subscriptions.Domain.Enums;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Identity;

namespace Wedding_Proposal_BE.Shared.Infrastructure.Data;

/// Deletes an account together with everything it owns. Used by both admin deletion and a
/// user deleting their own account, so the two can never drift apart.
public interface IUserDataRemover
{
    Task<Result> DeleteUserAsync(ApplicationUser user);
}

public class UserDataRemover : IUserDataRemover
{
    private readonly AppDbContext _dbContext;
    private readonly UserManager<ApplicationUser> _userManager;

    public UserDataRemover(AppDbContext dbContext, UserManager<ApplicationUser> userManager)
    {
        _dbContext = dbContext;
        _userManager = userManager;
    }

    public async Task<Result> DeleteUserAsync(ApplicationUser user)
    {
        // Nothing references Users by foreign key (profiles, requests, conversations… all hold
        // plain ids), so deleting only the user row would leave their profile live in Discover
        // and their requests/messages dangling. Stage removal of everything they own;
        // UserManager.DeleteAsync's SaveChanges then commits it with the user row, atomically.
        await StageRemovalAsync(user);

        var result = await _userManager.DeleteAsync(user);
        if (!result.Succeeded)
        {
            return Result.Failure(string.Join(" ", result.Errors.Select(e => e.Description)), "DELETE_FAILED");
        }

        return Result.Success();
    }

    private async Task StageRemovalAsync(ApplicationUser user)
    {
        var userId = user.Id;
        var profileIds = await _dbContext.Profiles.Where(p => p.UserId == userId).Select(p => p.Id).ToListAsync();

        // Profiles: Include so their photos/siblings (cascade children) are removed too.
        _dbContext.Profiles.RemoveRange(await _dbContext.Profiles
            .Include(p => p.Photos).Include(p => p.Siblings)
            .Where(p => p.UserId == userId).ToListAsync());

        _dbContext.ProfileFavourites.RemoveRange(await _dbContext.ProfileFavourites
            .Where(f => f.UserId == userId || profileIds.Contains(f.TargetProfileId)).ToListAsync());

        _dbContext.ProfileConnectionRequests.RemoveRange(await _dbContext.ProfileConnectionRequests
            .Where(r => r.RequesterUserId == userId || r.TargetUserId == userId).ToListAsync());

        var conversationIds = await _dbContext.Conversations
            .Where(c => c.UserAId == userId || c.UserBId == userId).Select(c => c.Id).ToListAsync();
        _dbContext.Messages.RemoveRange(await _dbContext.Messages
            .Where(m => conversationIds.Contains(m.ConversationId)).ToListAsync());
        _dbContext.Conversations.RemoveRange(await _dbContext.Conversations
            .Where(c => conversationIds.Contains(c.Id)).ToListAsync());

        _dbContext.UserBlocks.RemoveRange(await _dbContext.UserBlocks
            .Where(b => b.BlockerUserId == userId || b.BlockedUserId == userId).ToListAsync());

        // Reports this user filed go with them. Reports *against* them are kept: they are the
        // moderation record (with the reported name snapshotted) and admins may still need it.
        _dbContext.Reports.RemoveRange(await _dbContext.Reports.Where(r => r.ReporterUserId == userId).ToListAsync());

        // Notifications they received go with them. Ones *about* them (in other members'
        // feeds) are kept as history; opening their profile then simply reports it missing.
        _dbContext.UserNotifications.RemoveRange(await _dbContext.UserNotifications.Where(n => n.UserId == userId).ToListAsync());

        _dbContext.RefreshTokens.RemoveRange(await _dbContext.RefreshTokens.Where(t => t.UserId == userId).ToListAsync());

        // Their membership periods go with them. Payments are kept as the financial record
        // (they hold no personal details beyond the user id), but a checkout still waiting
        // is cancelled so it can never be confirmed for a deleted account.
        _dbContext.Subscriptions.RemoveRange(await _dbContext.Subscriptions.Where(s => s.UserId == userId).ToListAsync());
        foreach (var pending in await _dbContext.Payments
                     .Where(p => p.UserId == userId && p.Status == PaymentStatus.Pending).ToListAsync())
        {
            pending.Cancel();
        }

        var email = user.Email?.ToLowerInvariant();
        if (email is not null)
        {
            _dbContext.PasswordResetOtps.RemoveRange(await _dbContext.PasswordResetOtps.Where(o => o.Email == email).ToListAsync());
            _dbContext.EmailVerificationOtps.RemoveRange(await _dbContext.EmailVerificationOtps.Where(o => o.Email == email).ToListAsync());
        }
    }
}
