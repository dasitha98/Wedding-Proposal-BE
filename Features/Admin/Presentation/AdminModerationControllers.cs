using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wedding_Proposal_BE.Features.Admin.Application.DTOs;
using Wedding_Proposal_BE.Features.Admin.Application.Interfaces;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Identity;

namespace Wedding_Proposal_BE.Features.Admin.Presentation;

[ApiController]
[Route("api/admin/reports")]
[Authorize(Roles = RoleNames.AdminAccess)]
[AdminAudited]
public class AdminReportsController : ControllerBase
{
    private readonly IAdminReportService _service;

    public AdminReportsController(IAdminReportService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] AdminReportListRequest request)
    {
        var result = await _service.ListAsync(request.Status, request.Search, request.Page, request.PageSize);
        return Ok(ApiResponse<AdminPagedResponse<AdminReportDto>>.Ok(result.Value));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id)
    {
        var result = await _service.GetByIdAsync(id);
        return result.IsSuccess
            ? Ok(ApiResponse<AdminReportDto>.Ok(result.Value))
            : NotFound(ApiResponse<AdminReportDto>.Fail(result.Error!, result.ErrorCode));
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] AdminUpdateReportRequest request)
    {
        var reviewerId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var result = await _service.UpdateAsync(id, reviewerId, request);
        return result.IsSuccess
            ? Ok(ApiResponse<AdminReportDto>.Ok(result.Value))
            : BadRequest(ApiResponse<AdminReportDto>.Fail(result.Error!, result.ErrorCode));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var result = await _service.DeleteAsync(id);
        return result.IsSuccess ? Ok(ApiResponse.Ok()) : BadRequest(ApiResponse.Fail(result.Error!, result.ErrorCode));
    }
}

/// Read-only on purpose: there is no endpoint to edit or delete audit entries.
[ApiController]
[Route("api/admin/audit-logs")]
[Authorize(Roles = RoleNames.AdminAccess)]
public class AdminAuditLogsController : ControllerBase
{
    private readonly IAdminAuditLogService _service;

    public AdminAuditLogsController(IAdminAuditLogService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] AdminListRequest request)
    {
        var result = await _service.ListAsync(request.Search, request.Page, request.PageSize);
        return Ok(ApiResponse<AdminPagedResponse<AdminAuditLogDto>>.Ok(result.Value));
    }
}
