using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReserveCore.DTOs;
using ReserveCore.Services;

namespace ReserveCore.Controllers;

[ApiController]
[Route("api/resources")]
public sealed class ResourcesController(ResourceService resourceService) : ControllerBase
{
    [HttpPost]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(ResourceResponse), StatusCodes.Status201Created)]
    public async Task<ActionResult<ResourceResponse>> Create([FromBody] CreateResourceRequest request, CancellationToken ct)
    {
        var created = await resourceService.CreateAsync(request, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpGet]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IReadOnlyList<ResourceResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ResourceResponse>>> GetAvailable(
        [FromQuery] string? from,
        [FromQuery] string? to,
        [FromQuery] string? type,
        [FromQuery] int? minCapacity,
        CancellationToken ct)
    {
        var resources = await resourceService.GetAvailableAsync(from, to, type, minCapacity, ct);
        return Ok(resources);
    }

    [HttpGet("{id:int}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ResourceResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ResourceResponse>> GetById(int id, CancellationToken ct)
    {
        var resource = await resourceService.GetByIdAsync(id, ct);
        return Ok(resource);
    }

    [HttpGet("{id:int}/slots")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ResourceSlotsResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ResourceSlotsResponse>> GetDailySlots(
        int id,
        [FromQuery] string? date,
        [FromQuery] int? slotDurationMinutes,
        CancellationToken ct)
    {
        var slots = await resourceService.GetDailySlotsAsync(id, date, slotDurationMinutes, ct);
        return Ok(slots);
    }
}
