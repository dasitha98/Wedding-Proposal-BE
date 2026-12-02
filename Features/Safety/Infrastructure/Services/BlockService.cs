using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Profiles.Application;
using Wedding_Proposal_BE.Features.Profiles.Domain.Enums;
using Wedding_Proposal_BE.Features.Safety.Application.DTOs;
using Wedding_Proposal_BE.Features.Safety.Application.Interfaces;
using Wedding_Proposal_BE.Features.Safety.Domain.Entities;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;

namespace Wedding_Proposal_BE.Features.Safety.Infrastructure.Services;

public class BlockService : IBlockService
{
    private readonly AppDbContext _dbContext;

    public BlockService(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<Result<IReadOnlyList<BlockedProfileResponse>>> GetBlockedAsync(Guid userId)
    {
        var blocks = await _dbContext.UserBlocks
            .Where(b => b.BlockerUserId == userId)
            .OrderByDescending(b => b.CreatedAt)
            .ToListAsync();

        var blockedUserIds = blocks.Select(b => b.BlockedUserId).ToList();
        var profiles = await _dbContext.Profiles
            .Include(p => p.Photos)
            .Where(p => blockedUserIds.Contains(p.UserId))
            .ToDictionaryAsync(p => p.UserId);
        var lastActive = await Presence.LastActiveByUserAsync(_dbContext, blockedUserIds);

        var responses = blocks
            .Where(b => profiles.ContainsKey(b.BlockedUserId))
            .Select(b => new BlockedProfileResponse(
                ProfileSummaryMapper.ToSummary(profiles[b.BlockedUserId], lastActive.GetValueOrDefault(b.BlockedUserId)),
                b.CreatedAt))
            .ToList();

        return Result.Success<IReadOnlyList<BlockedProfileResponse>>(responses);
    }

    public async Task<Result> BlockAsync(Guid userId, Guid profileId)
    {
        var target = await _dbContext.Profiles.FirstOrDefaultAsync(p => p.Id == profileId);
        if (target is null)
        {
            return Result.Failure("This profile could not be found.", "PROFILE_NOT_FOUND");
        }

        if (target.UserId == userId)
        {
            return Result.Failure("You cannot block yourself.", "INVALID_TARGET");
        }

        if (await _dbContext.UserBlocks.AnyAsync(b => b.BlockerUserId == userId && b.BlockedUserId == target.UserId))
        {
            return Result.Success(); // Already blocked — blocking is idempotent.
        }

        _dbContext.UserBlocks.Add(UserBlock.Create(userId, target.UserId));

        // Blocking ends the connection. Pending and accepted requests between the pair are
        // removed — except rows that carry a decline history, which are set back to Declined
        // instead, so blocking/unblocking can't be used to reset the 3-declines limit.
        var requests = await _dbContext.ProfileConnectionRequests
            .Where(r => (r.RequesterUserId == userId && r.TargetUserId == target.UserId) ||
                        (r.RequesterUserId == target.UserId && r.TargetUserId == userId))
            .ToListAsync();
        foreach (var request in requests.Where(r => r.Status != ConnectionStatus.Declined))
        {
            if (request.DeclineCount > 0) request.Withdraw();
            else _dbContext.ProfileConnectionRequests.Remove(request);
        }

        // Neither side keeps the other saved.
        var myProfileId = await _dbContext.Profiles.Where(p => p.UserId == userId).Select(p => (Guid?)p.Id).FirstOrDefaultAsync();
        _dbContext.ProfileFavourites.RemoveRange(await _dbContext.ProfileFavourites
            .Where(f => (f.UserId == userId && f.TargetProfileId == target.Id) ||
                        (f.UserId == target.UserId && f.TargetProfileId == myProfileId))
            .ToListAsync());

        await _dbContext.SaveChangesAsync();
        return Result.Success();
    }

    public async Task<Result> UnblockAsync(Guid userId, Guid profileId)
    {
        var target = await _dbContext.Profiles.FirstOrDefaultAsync(p => p.Id == profileId);
        if (target is null)
        {
            return Result.Failure("This profile could not be found.", "PROFILE_NOT_FOUND");
        }

        var block = await _dbContext.UserBlocks.FirstOrDefaultAsync(b => b.BlockerUserId == userId && b.BlockedUserId == target.UserId);
        if (block is not null)
        {
            _dbContext.UserBlocks.Remove(block);
            await _dbContext.SaveChangesAsync();
        }

        return Result.Success();
    }
}
