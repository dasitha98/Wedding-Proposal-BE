using Microsoft.AspNetCore.Identity;
using Wedding_Proposal_BE.Features.Users.Application.DTOs;
using Wedding_Proposal_BE.Features.Users.Application.Interfaces;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;
using Wedding_Proposal_BE.Shared.Infrastructure.Identity;

namespace Wedding_Proposal_BE.Features.Users.Infrastructure.Services;

/// Reads user data via UserManager<T> (Identity already serves as the repository here) —
/// no custom repository abstraction is introduced over it.
public class UserService : IUserService
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IUserDataRemover _userDataRemover;

    public UserService(UserManager<ApplicationUser> userManager, IUserDataRemover userDataRemover)
    {
        _userManager = userManager;
        _userDataRemover = userDataRemover;
    }

    public async Task<Result<UserResponse>> GetByIdAsync(Guid userId)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return Result.Failure<UserResponse>("User not found.", "USER_NOT_FOUND");
        }

        return Result.Success(new UserResponse(
            user.Id, user.FirstName, user.LastName, user.Email ?? string.Empty, user.CreatedAt,
            await _userManager.HasPasswordAsync(user)));
    }

    public async Task<Result> DeleteAccountAsync(Guid userId, string? password)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return Result.Failure("User not found.", "USER_NOT_FOUND");
        }

        // Re-confirm with the password so a borrowed unlocked phone (or a stolen access token)
        // isn't enough to wipe the account.
        if (await _userManager.HasPasswordAsync(user))
        {
            if (string.IsNullOrEmpty(password))
            {
                return Result.Failure("Enter your password to delete your account.", "PASSWORD_REQUIRED");
            }

            if (!await _userManager.CheckPasswordAsync(user, password))
            {
                return Result.Failure("That password is incorrect.", "INVALID_PASSWORD");
            }
        }

        return await _userDataRemover.DeleteUserAsync(user);
    }
}
