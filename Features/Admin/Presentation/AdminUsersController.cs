using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wedding_Proposal_BE.Features.Admin.Application.DTOs;
using Wedding_Proposal_BE.Features.Admin.Application.Interfaces;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Identity;

namespace Wedding_Proposal_BE.Features.Admin.Presentation;

[ApiController]
[Route("api/admin/users")]
[Authorize(Roles = RoleNames.AdminAccess)]
[AdminAudited]
public class AdminUsersController : ControllerBase
{
    private readonly IAdminUserService _service;

    public AdminUsersController(IAdminUserService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] AdminListRequest request)
    {
        var result = await _service.ListAsync(request.Search, request.Page, request.PageSize);
        return Ok(ApiResponse<AdminPagedResponse<AdminUserDto>>.Ok(result.Value));
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] AdminCreateUserRequest request)
    {
        var result = await _service.CreateAsync(ActorId, request);
        return result.IsSuccess
            ? Ok(ApiResponse<AdminUserDto>.Ok(result.Value))
            : Failure(result.ErrorCode, ApiResponse<AdminUserDto>.Fail(result.Error!, result.ErrorCode));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id)
    {
        var result = await _service.GetByIdAsync(id);
        return result.IsSuccess
            ? Ok(ApiResponse<AdminUserDto>.Ok(result.Value))
            : NotFound(ApiResponse<AdminUserDto>.Fail(result.Error!, result.ErrorCode));
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] AdminUpdateUserRequest request)
    {
        var result = await _service.UpdateAsync(ActorId, id, request);
        return result.IsSuccess
            ? Ok(ApiResponse<AdminUserDto>.Ok(result.Value))
            : Failure(result.ErrorCode, ApiResponse<AdminUserDto>.Fail(result.Error!, result.ErrorCode));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var result = await _service.DeleteAsync(ActorId, id);
        return result.IsSuccess
            ? Ok(ApiResponse.Ok())
            : Failure(result.ErrorCode, ApiResponse.Fail(result.Error!, result.ErrorCode));
    }

    private Guid ActorId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// FORBIDDEN (role-hierarchy violations) is a 403; every other failure stays a 400.
    private IActionResult Failure(string? errorCode, object body) =>
        errorCode == "FORBIDDEN" ? StatusCode(StatusCodes.Status403Forbidden, body) : BadRequest(body);
}
