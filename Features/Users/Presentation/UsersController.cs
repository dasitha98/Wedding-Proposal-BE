using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wedding_Proposal_BE.Features.Users.Application.DTOs;
using Wedding_Proposal_BE.Features.Users.Application.Interfaces;
using Wedding_Proposal_BE.Shared.Common;

namespace Wedding_Proposal_BE.Features.Users.Presentation;

[ApiController]
[Route("api/users")]
[Authorize]
public class UsersController : ControllerBase
{
    private readonly IUserService _userService;

    public UsersController(IUserService userService)
    {
        _userService = userService;
    }

    [HttpGet("me")]
    public async Task<IActionResult> GetCurrentUser()
    {
        var result = await _userService.GetByIdAsync(CurrentUserId);
        return result.IsSuccess
            ? Ok(ApiResponse<UserResponse>.Ok(result.Value))
            : NotFound(ApiResponse<UserResponse>.Fail(result.Error!, result.ErrorCode));
    }

    /// POST rather than DELETE-with-a-body, which some proxies and clients drop.
    /// Rate limited like login, since it checks a password.
    [HttpPost("me/delete")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> DeleteAccount([FromBody] DeleteAccountRequest request)
    {
        var result = await _userService.DeleteAccountAsync(CurrentUserId, request.Password);
        return result.IsSuccess
            ? Ok(ApiResponse.Ok())
            : BadRequest(ApiResponse.Fail(result.Error!, result.ErrorCode));
    }

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
