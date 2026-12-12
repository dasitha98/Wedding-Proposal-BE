using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wedding_Proposal_BE.Features.Advertisements.Application.DTOs;
using Wedding_Proposal_BE.Features.Advertisements.Application.Interfaces;
using Wedding_Proposal_BE.Shared.Common;

namespace Wedding_Proposal_BE.Features.Advertisements.Presentation;

/// The ads in the member app's left menu. Open to guests too, as they can browse Discover.
[ApiController]
[Route("api/advertisements")]
[AllowAnonymous]
public class AdvertisementsController : ControllerBase
{
    private readonly IAdvertisementService _service;

    public AdvertisementsController(IAdvertisementService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> ListLive() =>
        Ok(ApiResponse<IReadOnlyList<AdvertisementResponse>>.Ok(await _service.ListLiveAsync()));
}
