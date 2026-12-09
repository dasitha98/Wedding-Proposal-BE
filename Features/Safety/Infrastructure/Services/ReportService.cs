using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Safety.Application.DTOs;
using Wedding_Proposal_BE.Features.Safety.Application.Interfaces;
using Wedding_Proposal_BE.Features.Safety.Domain.Entities;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;

namespace Wedding_Proposal_BE.Features.Safety.Infrastructure.Services;

public class ReportService : IReportService
{
    private readonly AppDbContext _dbContext;
    private readonly IBlockService _blockService;

    public ReportService(AppDbContext dbContext, IBlockService blockService)
    {
        _dbContext = dbContext;
        _blockService = blockService;
    }

    public async Task<Result<ReportResponse>> CreateAsync(Guid reporterUserId, CreateReportRequest request)
    {
        if (!Enum.IsDefined(request.Reason))
        {
            return Result.Failure<ReportResponse>("Choose a reason for the report.", "VALIDATION_ERROR");
        }

        var details = string.IsNullOrWhiteSpace(request.Details) ? null : request.Details.Trim();
        if (details is { Length: > Report.MaxDetailsLength })
        {
            return Result.Failure<ReportResponse>($"Details can be at most {Report.MaxDetailsLength} characters.", "VALIDATION_ERROR");
        }

        if (request.Reason == ReportReason.Other && details is null)
        {
            return Result.Failure<ReportResponse>("Please describe the problem.", "VALIDATION_ERROR");
        }

        var profile = await _dbContext.Profiles.FirstOrDefaultAsync(p => p.Id == request.ProfileId);
        if (profile is null)
        {
            return Result.Failure<ReportResponse>("This profile could not be found.", "PROFILE_NOT_FOUND");
        }

        if (profile.UserId == reporterUserId)
        {
            return Result.Failure<ReportResponse>("You cannot report yourself.", "INVALID_TARGET");
        }

        string? messageText = null;
        if (request.MessageId is { } messageId)
        {
            // Only a message the reported user sent in a conversation with the reporter — a
            // report can't be used to read or point at anyone else's messages.
            var (userAId, userBId) = reporterUserId.CompareTo(profile.UserId) <= 0
                ? (reporterUserId, profile.UserId)
                : (profile.UserId, reporterUserId);
            var conversationId = await _dbContext.Conversations
                .Where(c => c.UserAId == userAId && c.UserBId == userBId)
                .Select(c => (Guid?)c.Id)
                .FirstOrDefaultAsync();
            var message = conversationId is null
                ? null
                : await _dbContext.Messages.FirstOrDefaultAsync(m =>
                    m.Id == messageId && m.ConversationId == conversationId && m.SenderUserId == profile.UserId);
            if (message is null)
            {
                return Result.Failure<ReportResponse>("That message could not be found.", "MESSAGE_NOT_FOUND");
            }

            messageText = message.Text;
        }

        // Re-reporting the same thing while it's still open just returns the existing report.
        var report = await _dbContext.Reports.FirstOrDefaultAsync(r =>
            r.ReporterUserId == reporterUserId &&
            r.ReportedUserId == profile.UserId &&
            r.MessageId == request.MessageId &&
            r.Status == ReportStatus.Open);

        if (report is null)
        {
            report = Report.Create(
                reporterUserId, profile.UserId, profile.Id,
                $"{profile.FirstName} {profile.LastName}".Trim(),
                request.Reason, details, request.MessageId, messageText);
            _dbContext.Reports.Add(report);
            await _dbContext.SaveChangesAsync();
        }

        if (request.Block)
        {
            var blockResult = await _blockService.BlockAsync(reporterUserId, profile.Id);
            if (blockResult.IsFailure)
            {
                return Result.Failure<ReportResponse>(blockResult.Error!, blockResult.ErrorCode);
            }
        }

        return Result.Success(new ReportResponse(report.Id, report.Status, report.CreatedAt, request.Block));
    }
}
