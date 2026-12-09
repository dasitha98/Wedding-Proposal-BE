using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Auth.Application.DTOs;
using Wedding_Proposal_BE.Features.Auth.Application.Interfaces;
using Wedding_Proposal_BE.Features.Profiles.Domain.Enums;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;
using Wedding_Proposal_BE.Shared.Infrastructure.Identity;

namespace Wedding_Proposal_BE.Features.Auth.Infrastructure.Services;

public class AccountService : IAccountService
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IAuthResponseFactory _authResponseFactory;
    private readonly AppDbContext _dbContext;

    public AccountService(UserManager<ApplicationUser> userManager, IAuthResponseFactory authResponseFactory, AppDbContext dbContext)
    {
        _userManager = userManager;
        _authResponseFactory = authResponseFactory;
        _dbContext = dbContext;
    }

    public async Task<Result<AuthUserResponse>> UpdateAccountAsync(Guid userId, UpdateAccountRequest request)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return Result.Failure<AuthUserResponse>("Account not found.", "USER_NOT_FOUND");
        }

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        if (!string.Equals(normalizedEmail, user.Email, StringComparison.OrdinalIgnoreCase))
        {
            var owner = await _userManager.FindByEmailAsync(normalizedEmail);
            if (owner is not null && owner.Id != user.Id)
            {
                return Result.Failure<AuthUserResponse>("An account with that email already exists.", "EMAIL_IN_USE");
            }

            // Moving the account to a new address (where password resets will then go) is a
            // takeover path if all it needs is an access token, so re-confirm the password.
            if (!await _userManager.HasPasswordAsync(user))
            {
                return Result.Failure<AuthUserResponse>(
                    "Set a password first (use \"Forgot password\" on the sign-in screen), then change your email.", "PASSWORD_REQUIRED");
            }

            if (string.IsNullOrEmpty(request.CurrentPassword))
            {
                return Result.Failure<AuthUserResponse>("Enter your current password to change your email.", "PASSWORD_REQUIRED");
            }

            if (await _userManager.IsLockedOutAsync(user))
            {
                return Result.Failure<AuthUserResponse>("Too many incorrect attempts. Try again in a few minutes.", "TOO_MANY_ATTEMPTS");
            }

            if (!await _userManager.CheckPasswordAsync(user, request.CurrentPassword))
            {
                await _userManager.AccessFailedAsync(user);
                return Result.Failure<AuthUserResponse>("That password is incorrect.", "INVALID_PASSWORD");
            }

            await _userManager.SetEmailAsync(user, normalizedEmail);
            await _userManager.SetUserNameAsync(user, normalizedEmail);
        }

        var firstName = request.FirstName.Trim();
        var lastName = request.LastName.Trim();
        user.UpdateName(firstName, lastName);

        // The profile keeps its own copy of the name (that's what other users and the profile
        // screens show), so carry the change over — otherwise editing the account name
        // appears to do nothing. Skipped when a parent/guardian manages the profile: then the
        // account is theirs and the profile name is the candidate's, so the two differ on
        // purpose. UpdateAsync below saves this tracked change too, since UserManager and
        // this service share the same scoped AppDbContext.
        var profile = await _dbContext.Profiles.FirstOrDefaultAsync(p => p.UserId == userId);
        if (profile is not null && profile.ManagedBy is null or ManagedBy.Self)
        {
            profile.UpdateName(firstName, lastName);
        }

        var updateResult = await _userManager.UpdateAsync(user);
        if (!updateResult.Succeeded)
        {
            return Result.Failure<AuthUserResponse>(
                updateResult.Errors.FirstOrDefault()?.Description ?? "Could not update your account.", "UPDATE_FAILED");
        }

        return Result.Success(await _authResponseFactory.ToUserResponseAsync(user));
    }
}
