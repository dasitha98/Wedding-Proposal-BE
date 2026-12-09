using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Auth.Application.DTOs;
using Wedding_Proposal_BE.Features.Auth.Application.Interfaces;
using Wedding_Proposal_BE.Features.Auth.Domain.Entities;
using Wedding_Proposal_BE.Features.Auth.Infrastructure.Options;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;
using Wedding_Proposal_BE.Shared.Infrastructure.Identity;
using Microsoft.Extensions.Options;

namespace Wedding_Proposal_BE.Features.Auth.Infrastructure.Services;

public class SessionService : ISessionService
{
    /// A rotated refresh token presented again within this window is treated as a benign
    /// client race (two requests refreshing at once), not as theft.
    private static readonly TimeSpan ReuseGracePeriod = TimeSpan.FromSeconds(30);

    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ITokenService _tokenService;
    private readonly AppDbContext _dbContext;
    private readonly JwtOptions _jwtOptions;
    private readonly IAuthResponseFactory _authResponseFactory;
    private readonly IPasswordHasher<ApplicationUser> _passwordHasher;
    private readonly ILogger<SessionService> _logger;

    public SessionService(
        UserManager<ApplicationUser> userManager,
        ITokenService tokenService,
        AppDbContext dbContext,
        IOptions<JwtOptions> jwtOptions,
        IAuthResponseFactory authResponseFactory,
        IPasswordHasher<ApplicationUser> passwordHasher,
        ILogger<SessionService> logger)
    {
        _userManager = userManager;
        _tokenService = tokenService;
        _dbContext = dbContext;
        _jwtOptions = jwtOptions.Value;
        _authResponseFactory = authResponseFactory;
        _passwordHasher = passwordHasher;
        _logger = logger;
    }

    public async Task<Result<AuthResponse>> LoginAsync(LoginRequest request)
    {
        var user = await _userManager.FindByEmailAsync(request.Email);
        if (user is null)
        {
            // Spend the same password-hashing time as a real account, so response time
            // doesn't reveal which emails are registered.
            DummyPasswordCheck.Run(_passwordHasher, request.Password);
            return Result.Failure<AuthResponse>("Invalid email or password.", "INVALID_CREDENTIALS");
        }

        var suspended = AccountLockout.IsSuspended(user);
        if (!suspended && await _userManager.IsLockedOutAsync(user))
        {
            return Result.Failure<AuthResponse>(
                "Too many failed sign-in attempts. Try again in a few minutes or reset your password.", "TOO_MANY_ATTEMPTS");
        }

        var passwordValid = await _userManager.CheckPasswordAsync(user, request.Password);
        if (!passwordValid)
        {
            // Never count failures against a suspended account: AccessFailedAsync would
            // overwrite its permanent LockoutEnd with a 15-minute one.
            if (!suspended)
            {
                await _userManager.AccessFailedAsync(user);
            }

            return Result.Failure<AuthResponse>("Invalid email or password.", "INVALID_CREDENTIALS");
        }

        // Only reveal a suspension to someone who has proven they know the password.
        if (suspended)
        {
            return Result.Failure<AuthResponse>("This account has been suspended. Contact support for help.", "ACCOUNT_LOCKED");
        }

        if (await _userManager.GetAccessFailedCountAsync(user) > 0)
        {
            await _userManager.ResetAccessFailedCountAsync(user);
        }

        if (!user.EmailConfirmed)
        {
            return Result.Failure<AuthResponse>("Please verify your email before signing in.", "EMAIL_NOT_VERIFIED");
        }

        return Result.Success(await _authResponseFactory.IssueAsync(user));
    }

    public async Task<Result<AuthResponse>> RefreshAsync(string refreshToken)
    {
        var existingToken = await FindAsync(refreshToken);
        if (existingToken is null)
        {
            return InvalidRefreshToken();
        }

        if (existingToken.IsRevoked)
        {
            // A token that was rotated away is being presented again. Shortly after rotation
            // that is just two client requests racing; later it means the token was copied —
            // whoever holds the newer token may be the thief, so end every session.
            if (existingToken.ReplacedByToken is not null && existingToken.RevokedAt < DateTime.UtcNow - ReuseGracePeriod)
            {
                _logger.LogWarning("Refresh token reuse detected for user {UserId}; revoking all sessions", existingToken.UserId);
                await RevokeAllAsync(existingToken.UserId);
            }

            return InvalidRefreshToken();
        }

        if (existingToken.IsExpired)
        {
            return InvalidRefreshToken();
        }

        var user = await _userManager.FindByIdAsync(existingToken.UserId.ToString());
        if (user is null)
        {
            return InvalidRefreshToken();
        }

        // A suspension ends the session. (A temporary lockout from someone else's wrong
        // guesses deliberately doesn't — the owner's devices keep working.)
        if (AccountLockout.IsSuspended(user))
        {
            await RevokeAllAsync(user.Id);
            return InvalidRefreshToken();
        }

        var newRefreshTokenValue = _tokenService.GenerateRefreshTokenValue();
        var newRefreshTokenHash = RefreshTokenHasher.Hash(newRefreshTokenValue);

        // Claim the old token atomically: of several concurrent refreshes with the same token
        // exactly one may win, otherwise a single stolen token could fork into many sessions.
        if (!await TryRotateAsync(existingToken, newRefreshTokenHash))
        {
            return InvalidRefreshToken();
        }

        _dbContext.RefreshTokens.Add(existingToken.IssueRotation(newRefreshTokenHash, TimeSpan.FromDays(_jwtOptions.RefreshTokenDays), TimeSpan.FromDays(_jwtOptions.MaxSessionDays)));
        await _dbContext.SaveChangesAsync();

        await _authResponseFactory.EnsureSecurityStampAsync(user);
        var roles = await _userManager.GetRolesAsync(user);
        var (accessToken, expiresAt) = _tokenService.CreateAccessToken(user, roles);

        return Result.Success(new AuthResponse(accessToken, expiresAt, newRefreshTokenValue, await _authResponseFactory.ToUserResponseAsync(user)));
    }

    public async Task<Result> RevokeAsync(string refreshToken)
    {
        var existingToken = await FindAsync(refreshToken);

        if (existingToken is null || !existingToken.IsActive)
        {
            return Result.Failure("Refresh token is invalid or already revoked.", "INVALID_REFRESH_TOKEN");
        }

        existingToken.Revoke();
        await _dbContext.SaveChangesAsync();

        return Result.Success();
    }

    private async Task<RefreshToken?> FindAsync(string refreshToken)
    {
        if (string.IsNullOrEmpty(refreshToken)) return null;

        var hash = RefreshTokenHasher.Hash(refreshToken);
        return await _dbContext.RefreshTokens.FirstOrDefaultAsync(rt => rt.Token == hash)
            // Transitional: tokens issued before hashing was introduced are stored as-is.
            // They expire within Jwt:RefreshTokenDays of the deploy; remove this fallback then.
            ?? await _dbContext.RefreshTokens.FirstOrDefaultAsync(rt => rt.Token == refreshToken);
    }

    private async Task<bool> TryRotateAsync(RefreshToken token, string replacedByHash)
    {
        if (!_dbContext.Database.IsRelational())
        {
            // In-memory provider (tests/dev without Postgres): no conditional UPDATE available.
            token.Revoke(replacedByHash);
            await _dbContext.SaveChangesAsync();
            return true;
        }

        var now = DateTime.UtcNow;
        var claimed = await _dbContext.RefreshTokens
            .Where(t => t.Id == token.Id && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAt, now)
                .SetProperty(t => t.ReplacedByToken, replacedByHash));

        return claimed == 1;
    }

    private async Task RevokeAllAsync(Guid userId)
    {
        var active = await _dbContext.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null).ToListAsync();
        foreach (var token in active)
        {
            token.Revoke();
        }

        await _dbContext.SaveChangesAsync();
    }

    private static Result<AuthResponse> InvalidRefreshToken() =>
        Result.Failure<AuthResponse>("Refresh token is invalid or expired.", "INVALID_REFRESH_TOKEN");
}

/// Verifies a password against a fixed hash, for code paths where no real account exists, so
/// they cost the same PBKDF2 time as a real check.
public static class DummyPasswordCheck
{
    private static readonly ApplicationUser Placeholder = ApplicationUser.Create("nobody@invalid", "x", "x");
    private static string? _hash;

    public static void Run(IPasswordHasher<ApplicationUser> hasher, string password)
    {
        _hash ??= hasher.HashPassword(Placeholder, Guid.NewGuid().ToString());
        hasher.VerifyHashedPassword(Placeholder, _hash, password ?? string.Empty);
    }
}
