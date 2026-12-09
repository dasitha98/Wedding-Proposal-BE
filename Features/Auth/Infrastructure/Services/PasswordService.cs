using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Auth.Application.DTOs;
using Wedding_Proposal_BE.Features.Auth.Application.Interfaces;
using Wedding_Proposal_BE.Features.Auth.Domain.Entities;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;
using Wedding_Proposal_BE.Shared.Infrastructure.Identity;

namespace Wedding_Proposal_BE.Features.Auth.Infrastructure.Services;

public class PasswordService : IPasswordService
{
    private static readonly TimeSpan OtpValidFor = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan OtpResendCooldown = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ResetTokenValidFor = TimeSpan.FromMinutes(10);

    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PasswordService> _logger;
    private readonly AppDbContext _dbContext;
    private readonly ITokenService _tokenService;
    private readonly IAuthResponseFactory _authResponseFactory;
    private readonly OtpIssueLimiter _otpIssueLimiter;

    public PasswordService(
        UserManager<ApplicationUser> userManager,
        IServiceScopeFactory scopeFactory,
        ILogger<PasswordService> logger,
        AppDbContext dbContext,
        ITokenService tokenService,
        IAuthResponseFactory authResponseFactory,
        OtpIssueLimiter otpIssueLimiter)
    {
        _userManager = userManager;
        _scopeFactory = scopeFactory;
        _logger = logger;
        _dbContext = dbContext;
        _tokenService = tokenService;
        _authResponseFactory = authResponseFactory;
        _otpIssueLimiter = otpIssueLimiter;
    }

    public async Task<Result<RequestPasswordResetOtpResponse>> RequestPasswordResetOtpAsync(string email)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(normalizedEmail))
        {
            return Result.Failure<RequestPasswordResetOtpResponse>("Enter your email address.", "VALIDATION_ERROR");
        }

        // Account enumeration: the response must not reveal whether this email is registered.
        // An unknown email goes through exactly the same steps — an OTP row is stored (with a
        // random code nobody receives), so the cooldown, expiry and wrong-code answers that
        // follow are identical too. Only the email itself is skipped.
        var user = await _userManager.FindByEmailAsync(normalizedEmail);

        var existing = await _dbContext.PasswordResetOtps.FirstOrDefaultAsync(o => o.Email == normalizedEmail);
        if (existing is not null)
        {
            if (existing.ResendAvailableAt > DateTime.UtcNow)
            {
                var waitSeconds = (int)Math.Ceiling((existing.ResendAvailableAt - DateTime.UtcNow).TotalSeconds);
                return Result.Failure<RequestPasswordResetOtpResponse>($"Please wait {waitSeconds}s before requesting another code.", "OTP_COOLDOWN");
            }

            _dbContext.PasswordResetOtps.Remove(existing);
        }

        // Counted for unknown emails too, so the answer stays identical either way.
        if (!_otpIssueLimiter.TryAcquire("password-reset", normalizedEmail))
        {
            return Result.Failure<RequestPasswordResetOtpResponse>(
                "Too many codes were requested for this email today. Try again tomorrow.", "OTP_LIMIT");
        }

        var code = OtpCodeGenerator.GenerateCode();
        var otp = PasswordResetOtp.Issue(normalizedEmail, OtpCodeGenerator.Hash(code), OtpValidFor, OtpResendCooldown);
        _dbContext.PasswordResetOtps.Add(otp);
        await _dbContext.SaveChangesAsync();

        if (user is not null)
        {
            // Sent off the request path so the response time is the same whether or not the
            // account exists (awaiting the email provider only for real accounts would leak it).
            SendInBackground(normalizedEmail, code);
        }

        return Result.Success(new RequestPasswordResetOtpResponse((int)OtpValidFor.TotalSeconds, (int)OtpResendCooldown.TotalSeconds));
    }

    public async Task<Result<VerifyPasswordResetOtpResponse>> VerifyPasswordResetOtpAsync(string email, string code)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var otp = await _dbContext.PasswordResetOtps.FirstOrDefaultAsync(o => o.Email == normalizedEmail);
        if (otp is null || otp.IsExpired || otp.IsConsumed)
        {
            return Result.Failure<VerifyPasswordResetOtpResponse>("This code has expired. Request a new one.", "OTP_EXPIRED");
        }

        if (!otp.TryConsume(OtpCodeGenerator.Hash(code)))
        {
            await _dbContext.SaveChangesAsync();
            return otp.AttemptsRemaining <= 0
                ? Result.Failure<VerifyPasswordResetOtpResponse>("Too many incorrect attempts. Request a new code.", "OTP_LOCKED")
                : Result.Failure<VerifyPasswordResetOtpResponse>($"Incorrect code. {otp.AttemptsRemaining} attempt(s) remaining.", "OTP_INCORRECT");
        }

        await _dbContext.SaveChangesAsync();

        var user = await _userManager.FindByEmailAsync(normalizedEmail);
        if (user is null)
        {
            // Practically unreachable (nobody receives the code for an unknown email), but if the
            // account was deleted in between, answer like any other dead code.
            return Result.Failure<VerifyPasswordResetOtpResponse>("This code has expired. Request a new one.", "OTP_EXPIRED");
        }

        var resetToken = _tokenService.CreateResetToken(normalizedEmail, await _userManager.GetSecurityStampAsync(user), ResetTokenValidFor);
        return Result.Success(new VerifyPasswordResetOtpResponse(resetToken));
    }

    public async Task<Result> ResetPasswordAsync(string resetToken, string newPassword)
    {
        var claims = _tokenService.ValidateResetToken(resetToken);
        if (claims is null)
        {
            return Result.Failure("This reset link has expired. Start over.", "INVALID_RESET_TOKEN");
        }

        var user = await _userManager.FindByEmailAsync(claims.Value.Email);
        // The stamp rotates on every successful password change/reset, so a token that was
        // already used (or issued before a later password change) no longer matches.
        if (user is null || await _userManager.GetSecurityStampAsync(user) != claims.Value.SecurityStamp)
        {
            return Result.Failure("This reset link has expired. Start over.", "INVALID_RESET_TOKEN");
        }

        var resetPasswordToken = await _userManager.GeneratePasswordResetTokenAsync(user);
        var result = await _userManager.ResetPasswordAsync(user, resetPasswordToken, newPassword);
        if (!result.Succeeded)
        {
            var message = string.Join(" ", result.Errors.Select(e => e.Description));
            return Result.Failure(message, "RESET_FAILED");
        }

        // The owner just proved control of the email: lift a temporary lockout caused by
        // someone guessing the password (but never an admin suspension).
        if (!AccountLockout.IsSuspended(user))
        {
            await _userManager.ResetAccessFailedCountAsync(user);
            await _userManager.SetLockoutEndDateAsync(user, null);
        }

        await _authResponseFactory.RevokeAllSessionsAsync(user.Id);
        return Result.Success();
    }

    public async Task<Result<AuthResponse>> ChangePasswordAsync(Guid userId, string currentPassword, string newPassword)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return Result.Failure<AuthResponse>("Account not found.", "USER_NOT_FOUND");
        }

        // Someone holding a stolen access token could otherwise guess the current password
        // here without limit, then take the account over for good.
        if (await _userManager.IsLockedOutAsync(user))
        {
            return Result.Failure<AuthResponse>("Too many incorrect attempts. Try again in a few minutes.", "TOO_MANY_ATTEMPTS");
        }

        if (!await _userManager.CheckPasswordAsync(user, currentPassword))
        {
            await _userManager.AccessFailedAsync(user);
            return Result.Failure<AuthResponse>("Your current password is incorrect.", "CHANGE_PASSWORD_FAILED");
        }

        var result = await _userManager.ChangePasswordAsync(user, currentPassword, newPassword);
        if (!result.Succeeded)
        {
            var message = string.Join(" ", result.Errors.Select(e => e.Description));
            return Result.Failure<AuthResponse>(message, "CHANGE_PASSWORD_FAILED");
        }

        await _userManager.ResetAccessFailedCountAsync(user);

        // ChangePasswordAsync rotated the security stamp, so every access token issued before
        // now is already rejected; end the refresh sessions too and hand the caller a new one.
        await _authResponseFactory.RevokeAllSessionsAsync(user.Id);
        return Result.Success(await _authResponseFactory.IssueAsync(user));
    }

    private void SendInBackground(string email, string code)
    {
        // Its own DI scope: the request's scope (and its DbContext/HttpClient) is disposed as
        // soon as the response is written.
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var otpSender = scope.ServiceProvider.GetRequiredService<IOtpSender>();
                await otpSender.SendAsync(email, code, OtpPurpose.PasswordReset, OtpValidFor);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send the password-reset code email");
            }
        });
    }
}
