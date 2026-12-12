using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wedding_Proposal_BE.Features.Admin.Presentation;
using Wedding_Proposal_BE.Features.Advertisements.Application.DTOs;
using Wedding_Proposal_BE.Features.Advertisements.Application.Interfaces;
using Wedding_Proposal_BE.Shared.Common;
using Wedding_Proposal_BE.Shared.Infrastructure.Identity;

namespace Wedding_Proposal_BE.Features.Advertisements.Presentation;

/// Managing the left-menu ads. Super admins only: plain admins are refused. Every change is
/// written to the admin audit log.
[ApiController]
[Route("api/admin/advertisements")]
[Authorize(Roles = RoleNames.SuperAdmin)]
[AdminAudited]
public class AdminAdvertisementsController : ControllerBase
{
    private readonly IAdvertisementService _service;

    public AdminAdvertisementsController(IAdvertisementService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> List() =>
        Ok(ApiResponse<IReadOnlyList<AdminAdvertisementDto>>.Ok(await _service.ListAllAsync()));

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] AdminAdvertisementWriteRequest request) =>
        Respond(await _service.CreateAsync(request));

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] AdminAdvertisementWriteRequest request) =>
        Respond(await _service.UpdateAsync(id, request));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var result = await _service.DeleteAsync(id);
        return result.IsSuccess
            ? Ok(ApiResponse.Ok())
            : StatusCode(StatusOf(result.ErrorCode), ApiResponse.Fail(result.Error!, result.ErrorCode));
    }

    /// Uploads an ad image (multipart field "file": JPG, PNG or WebP, up to 5MB) and returns its
    /// public URL, to send as imageUrl when creating or updating an ad.
    [HttpPost("images")]
    [RequestSizeLimit(6 * 1024 * 1024)]
    public async Task<IActionResult> UploadImage(IFormFile? file)
    {
        if (file is null)
            return BadRequest(ApiResponse<AdvertisementImageResponse>.Fail("Choose an image to upload.", "NO_FILE"));

        await using var stream = file.OpenReadStream();
        return Respond(await _service.UploadImageAsync(new AdvertisementImageUpload(stream, file.Length)));
    }

    private IActionResult Respond<T>(Result<T> result) => result.IsSuccess
        ? Ok(ApiResponse<T>.Ok(result.Value))
        : StatusCode(StatusOf(result.ErrorCode), ApiResponse<T>.Fail(result.Error!, result.ErrorCode));

    private static int StatusOf(string? errorCode) => errorCode == "ADVERTISEMENT_NOT_FOUND"
        ? StatusCodes.Status404NotFound
        : StatusCodes.Status400BadRequest;
}
