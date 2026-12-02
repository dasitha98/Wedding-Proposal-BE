using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wedding_Proposal_BE.Features.Safety.Application.DTOs;
using Wedding_Proposal_BE.Features.Safety.Application.Interfaces;
using Wedding_Proposal_BE.Shared.Common;

namespace Wedding_Proposal_BE.Features.Safety.Presentation;

[ApiController]
[Route("api")]
[Authorize]
public class SafetyController : ControllerBase
{
    private readonly IBlockService _blockService;
    private readonly IReportService _reportService;

    public SafetyController(IBlockService blockService, IReportService reportService)
    {
        _blockService = blockService;
        _reportService = reportService;
    }

    [HttpGet("blocks")]
    public async Task<IActionResult> GetBlocked()
    {
        var result = await _blockService.GetBlockedAsync(CurrentUserId);
        return Ok(ApiResponse<IReadOnlyList<BlockedProfileResponse>>.Ok(result.Value));
    }

    [HttpPost("blocks/{profileId:guid}")]
    public async Task<IActionResult> Block(Guid profileId)
    {
        var result = await _blockService.BlockAsync(CurrentUserId, profileId);
        return result.IsSuccess ? Ok(ApiResponse.Ok()) : BadRequest(ApiResponse.Fail(result.Error!, result.ErrorCode));
    }

    [HttpDelete("blocks/{profileId:guid}")]
    public async Task<IActionResult> Unblock(Guid profileId)
    {
        var result = await _blockService.UnblockAsync(CurrentUserId, profileId);
        return result.IsSuccess ? Ok(ApiResponse.Ok()) : BadRequest(ApiResponse.Fail(result.Error!, result.ErrorCode));
    }

    [HttpPost("reports")]
    public async Task<IActionResult> Report([FromBody] CreateReportRequest request)
    {
        var result = await _reportService.CreateAsync(CurrentUserId, request);
        return result.IsSuccess
            ? Ok(ApiResponse<ReportResponse>.Ok(result.Value))
            : BadRequest(ApiResponse<ReportResponse>.Fail(result.Error!, result.ErrorCode));
    }

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
