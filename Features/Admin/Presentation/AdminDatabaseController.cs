using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wedding_Proposal_BE.Features.Admin.Application.DTOs;
using Wedding_Proposal_BE.Features.Admin.Application.Interfaces;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Identity;

namespace Wedding_Proposal_BE.Features.Admin.Presentation;

/// Every database table, row by row. Super admins only: unlike the other admin endpoints,
/// plain admins are refused.
[ApiController]
[Route("api/admin/database/tables")]
[Authorize(Roles = RoleNames.SuperAdmin)]
[AdminAudited]
public class AdminDatabaseController : ControllerBase
{
    private readonly IAdminDatabaseService _service;

    public AdminDatabaseController(IAdminDatabaseService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> ListTables() =>
        Ok(ApiResponse<IReadOnlyList<AdminDbTableDto>>.Ok(await _service.ListTablesAsync()));

    [HttpGet("{table}/rows")]
    public async Task<IActionResult> ListRows(string table, [FromQuery] AdminDbRowListRequest request) =>
        Respond(await _service.ListRowsAsync(table, request));

    [HttpGet("{table}/rows/{key}")]
    public async Task<IActionResult> GetRow(string table, string key) =>
        Respond(await _service.GetRowAsync(table, key));

    [HttpPost("{table}/rows")]
    public async Task<IActionResult> Create(string table, [FromBody] AdminDbRowWriteRequest request) =>
        Respond(await _service.CreateRowAsync(ActorId, table, request.Values));

    [HttpPut("{table}/rows/{key}")]
    public async Task<IActionResult> Update(string table, string key, [FromBody] AdminDbRowWriteRequest request) =>
        Respond(await _service.UpdateRowAsync(ActorId, table, key, request.Values));

    [HttpDelete("{table}/rows/{key}")]
    public async Task<IActionResult> Delete(string table, string key)
    {
        var result = await _service.DeleteRowAsync(ActorId, table, key);
        return result.IsSuccess
            ? Ok(ApiResponse.Ok())
            : StatusCode(StatusOf(result.ErrorCode), ApiResponse.Fail(result.Error!, result.ErrorCode));
    }

    private Guid ActorId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private IActionResult Respond<T>(Result<T> result) => result.IsSuccess
        ? Ok(ApiResponse<T>.Ok(result.Value))
        : StatusCode(StatusOf(result.ErrorCode), ApiResponse<T>.Fail(result.Error!, result.ErrorCode));

    private static int StatusOf(string? errorCode) => errorCode switch
    {
        "FORBIDDEN" => StatusCodes.Status403Forbidden,
        "TABLE_NOT_FOUND" or "ROW_NOT_FOUND" => StatusCodes.Status404NotFound,
        _ => StatusCodes.Status400BadRequest
    };
}
