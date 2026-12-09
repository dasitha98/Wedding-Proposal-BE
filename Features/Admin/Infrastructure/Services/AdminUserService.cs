using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Wedding_Proposal_BE.Features.Admin.Application.DTOs;
using Wedding_Proposal_BE.Features.Admin.Application.Interfaces;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Data;
using Wedding_Proposal_BE.Shared.Infrastructure.Identity;

namespace Wedding_Proposal_BE.Features.Admin.Infrastructure.Services;

public class AdminUserService : IAdminUserService
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly RoleManager<IdentityRole<Guid>> _roleManager;
    private readonly AppDbContext _dbContext;
    private readonly IUserDataRemover _userDataRemover;

    public AdminUserService(
        UserManager<ApplicationUser> userManager, RoleManager<IdentityRole<Guid>> roleManager, AppDbContext dbContext, IUserDataRemover userDataRemover)
    {
        _userManager = userManager;
        _roleManager = roleManager;
        _dbContext = dbContext;
        _userDataRemover = userDataRemover;
    }

    public async Task<Result<AdminPagedResponse<AdminUserDto>>> ListAsync(string? search, int page, int pageSize)
    {
        var query = _userManager.Users.AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(u =>
                u.FirstName.ToLower().Contains(term) ||
                u.LastName.ToLower().Contains(term) ||
                (u.Email ?? string.Empty).ToLower().Contains(term));
        }
        query = query.OrderByDescending(u => u.CreatedAt);

        var paged = await AdminPaging.ToPagedAsync(query, page, pageSize, u => u);
        var dtos = await ToDtosAsync(paged.Items);

        return Result.Success(new AdminPagedResponse<AdminUserDto>(dtos, paged.TotalCount, paged.TotalPages, paged.Page, paged.PageSize));
    }

    public async Task<Result<AdminUserDto>> CreateAsync(Guid actorId, AdminCreateUserRequest request)
    {
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var existing = await _userManager.FindByEmailAsync(normalizedEmail);
        if (existing is not null)
        {
            return Result.Failure<AdminUserDto>("An account with that email already exists.", "EMAIL_IN_USE");
        }

        // Checked before creating anything: AddToRolesAsync throws on an unknown role, which
        // used to surface as a 500 after the account had already been created without roles.
        var roles = (request.Roles ?? []).Append(RoleNames.User).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (await ValidateRolesAsync(roles) is { } roleError)
        {
            return Result.Failure<AdminUserDto>(roleError, "INVALID_ROLE");
        }

        if (roles.Any(IsPrivileged) && !await IsSuperAdminAsync(actorId))
        {
            return Forbidden<AdminUserDto>("Only a super admin can create admin accounts.");
        }

        if (string.IsNullOrWhiteSpace(request.FirstName))
        {
            return Result.Failure<AdminUserDto>("First name is required.", "VALIDATION_ERROR");
        }

        var user = ApplicationUser.Create(normalizedEmail, request.FirstName.Trim(), (request.LastName ?? string.Empty).Trim());
        user.EmailConfirmed = true;
        var createResult = await _userManager.CreateAsync(user, request.Password);
        if (!createResult.Succeeded)
        {
            var message = string.Join(" ", createResult.Errors.Select(e => e.Description));
            return Result.Failure<AdminUserDto>(message, "CREATE_FAILED");
        }

        await _userManager.AddToRolesAsync(user, roles);

        return Result.Success(await ToDtoAsync(user));
    }

    public async Task<Result<AdminUserDto>> GetByIdAsync(Guid id)
    {
        var user = await _userManager.FindByIdAsync(id.ToString());
        if (user is null)
        {
            return Result.Failure<AdminUserDto>("User not found.", "USER_NOT_FOUND");
        }

        return Result.Success(await ToDtoAsync(user));
    }

    public async Task<Result<AdminUserDto>> UpdateAsync(Guid actorId, Guid id, AdminUpdateUserRequest request)
    {
        var user = await _userManager.FindByIdAsync(id.ToString());
        if (user is null)
        {
            return Result.Failure<AdminUserDto>("User not found.", "USER_NOT_FOUND");
        }

        // Validate everything up front so a bad role or blank name can't leave a half-applied update.
        if (request.Roles is not null && await ValidateRolesAsync(request.Roles) is { } roleError)
        {
            return Result.Failure<AdminUserDto>(roleError, "INVALID_ROLE");
        }

        var targetRoles = await _userManager.GetRolesAsync(user);
        var rolesChange = request.Roles is not null && !targetRoles.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(request.Roles);
        if (await CheckHierarchyAsync(actorId, user, targetRoles) is { } denied)
        {
            return Forbidden<AdminUserDto>(denied);
        }

        if (user.Id == actorId && (request.IsLockedOut == true || rolesChange))
        {
            // Stops an admin from locking themselves out or giving up the last admin seat by accident.
            return Forbidden<AdminUserDto>("You can't suspend yourself or change your own roles.");
        }

        if (rolesChange && !await IsSuperAdminAsync(actorId)
            && !targetRoles.Where(IsPrivileged).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(request.Roles!.Where(IsPrivileged)))
        {
            return Forbidden<AdminUserDto>("Only a super admin can grant or remove admin roles.");
        }

        if (request.FirstName is { } fn && string.IsNullOrWhiteSpace(fn))
        {
            return Result.Failure<AdminUserDto>("First name cannot be blank.", "VALIDATION_ERROR");
        }

        if (request.FirstName is not null || request.LastName is not null)
        {
            user.UpdateName(request.FirstName?.Trim() ?? user.FirstName, request.LastName?.Trim() ?? user.LastName);
        }

        if (!string.IsNullOrWhiteSpace(request.Email) && !string.Equals(request.Email, user.Email, StringComparison.OrdinalIgnoreCase))
        {
            var normalizedEmail = request.Email.Trim().ToLowerInvariant();
            var owner = await _userManager.FindByEmailAsync(normalizedEmail);
            if (owner is not null && owner.Id != user.Id)
            {
                return Result.Failure<AdminUserDto>("An account with that email already exists.", "EMAIL_IN_USE");
            }

            // SetEmailAsync resets EmailConfirmed to false. An admin changing the address is
            // vouching for it (like admin-created accounts), so keep the previous verified state
            // unless the request sets EmailConfirmed explicitly — otherwise the user was
            // silently locked out with EMAIL_NOT_VERIFIED.
            var wasConfirmed = user.EmailConfirmed;
            await _userManager.SetEmailAsync(user, normalizedEmail);
            await _userManager.SetUserNameAsync(user, normalizedEmail);
            user.EmailConfirmed = wasConfirmed;
        }

        if (request.EmailConfirmed.HasValue)
        {
            user.EmailConfirmed = request.EmailConfirmed.Value;
        }

        await _userManager.UpdateAsync(user);

        if (request.IsLockedOut.HasValue)
        {
            if (request.IsLockedOut.Value)
            {
                user.LockoutEnabled = true;
                await _userManager.UpdateAsync(user);
                await _userManager.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue);
                // End their existing sessions too, not just future logins: revoke the refresh
                // tokens, and rotate the stamp so outstanding access tokens are rejected now.
                await RevokeRefreshTokensAsync(user.Id);
                await _userManager.UpdateSecurityStampAsync(user);
            }
            else
            {
                await _userManager.SetLockoutEndDateAsync(user, null);
                await _userManager.ResetAccessFailedCountAsync(user);
            }
        }

        if (request.Roles is not null && rolesChange)
        {
            var rolesToRemove = targetRoles.Except(request.Roles, StringComparer.OrdinalIgnoreCase).ToList();
            var rolesToAdd = request.Roles.Except(targetRoles, StringComparer.OrdinalIgnoreCase).ToList();
            if (rolesToRemove.Count > 0) await _userManager.RemoveFromRolesAsync(user, rolesToRemove);
            if (rolesToAdd.Count > 0) await _userManager.AddToRolesAsync(user, rolesToAdd);

            // Roles are baked into access tokens: without this a demoted admin kept admin access
            // until their token expired. Their next refresh picks up the new roles.
            await _userManager.UpdateSecurityStampAsync(user);
        }

        return Result.Success(await ToDtoAsync(user));
    }

    public async Task<Result> DeleteAsync(Guid actorId, Guid id)
    {
        var user = await _userManager.FindByIdAsync(id.ToString());
        if (user is null)
        {
            return Result.Failure("User not found.", "USER_NOT_FOUND");
        }

        if (user.Id == actorId)
        {
            return Result.Failure("You can't delete your own account from the admin panel.", "FORBIDDEN");
        }

        if (await CheckHierarchyAsync(actorId, user, await _userManager.GetRolesAsync(user)) is { } denied)
        {
            return Result.Failure(denied, "FORBIDDEN");
        }

        // Shared with self-service account deletion — removes the profile, requests,
        // conversations, blocks, filed reports, sessions and OTPs together with the user row.
        return await _userDataRemover.DeleteUserAsync(user);
    }

    /// Role hierarchy: a plain Admin moderates regular users only. Accounts holding Admin or
    /// SuperAdmin can be edited, suspended or deleted only by a SuperAdmin (or, for harmless
    /// edits, by themselves) — otherwise any admin could take over or lock out every other one.
    private async Task<string?> CheckHierarchyAsync(Guid actorId, ApplicationUser target, IEnumerable<string> targetRoles)
    {
        if (target.Id == actorId || !targetRoles.Any(IsPrivileged) || await IsSuperAdminAsync(actorId))
        {
            return null;
        }

        return "Only a super admin can change other admin accounts.";
    }

    private async Task<bool> IsSuperAdminAsync(Guid userId)
    {
        var actor = await _userManager.FindByIdAsync(userId.ToString());
        return actor is not null && await _userManager.IsInRoleAsync(actor, RoleNames.SuperAdmin);
    }

    private static bool IsPrivileged(string role) =>
        role.Equals(RoleNames.Admin, StringComparison.OrdinalIgnoreCase) || role.Equals(RoleNames.SuperAdmin, StringComparison.OrdinalIgnoreCase);

    private static Result<T> Forbidden<T>(string message) => Result.Failure<T>(message, "FORBIDDEN");

    private async Task<string?> ValidateRolesAsync(IEnumerable<string> roles)
    {
        foreach (var role in roles)
        {
            if (!RoleNames.All.Contains(role, StringComparer.OrdinalIgnoreCase) || !await _roleManager.RoleExistsAsync(role))
            {
                return $"Unknown role '{role}'. Valid roles: {string.Join(", ", RoleNames.All)}.";
            }
        }

        return null;
    }

    private async Task RevokeRefreshTokensAsync(Guid userId)
    {
        var activeTokens = await _dbContext.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null).ToListAsync();
        foreach (var token in activeTokens)
        {
            token.Revoke();
        }

        await _dbContext.SaveChangesAsync();
    }

    private async Task<AdminUserDto> ToDtoAsync(ApplicationUser user)
    {
        var roles = await _userManager.GetRolesAsync(user);
        var isLockedOut = await _userManager.IsLockedOutAsync(user);
        var profileId = await _dbContext.Profiles.Where(p => p.UserId == user.Id).Select(p => (Guid?)p.Id).FirstOrDefaultAsync();
        return new AdminUserDto(user.Id, user.FirstName, user.LastName, user.Email ?? string.Empty, user.EmailConfirmed, isLockedOut, user.CreatedAt, user.LastActiveAt, roles.ToList(), profileId);
    }

    private async Task<List<AdminUserDto>> ToDtosAsync(IReadOnlyList<ApplicationUser> users)
    {
        var userIds = users.Select(u => u.Id).ToList();
        var now = DateTimeOffset.UtcNow;

        var rolesByUser = await (
            from ur in _dbContext.UserRoles
            join r in _dbContext.Roles on ur.RoleId equals r.Id
            where userIds.Contains(ur.UserId)
            select new { ur.UserId, r.Name }
        ).ToListAsync();

        var rolesLookup = rolesByUser
            .GroupBy(x => x.UserId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(x => x.Name ?? string.Empty).ToList());

        var profileLookup = await _dbContext.Profiles
            .Where(p => userIds.Contains(p.UserId))
            .ToDictionaryAsync(p => p.UserId, p => p.Id);

        return users.Select(u => new AdminUserDto(
            u.Id, u.FirstName, u.LastName, u.Email ?? string.Empty, u.EmailConfirmed,
            u.LockoutEnabled && u.LockoutEnd.HasValue && u.LockoutEnd > now,
            u.CreatedAt,
            u.LastActiveAt,
            rolesLookup.TryGetValue(u.Id, out var roles) ? roles : [],
            profileLookup.TryGetValue(u.Id, out var profileId) ? profileId : null)).ToList();
    }
}
