using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReserveCore.Domain.Exceptions;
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
        Response.Headers.ETag = $"\"{created.RowVersion}\"";
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPut("{id:int}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(ResourceResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ResourceResponse>> Update(
        int id,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        [FromBody] UpdateResourceRequest request,
        CancellationToken ct)
    {
        long? parsedIfMatch = null;
        if (!string.IsNullOrWhiteSpace(ifMatch))
        {
            var cleaned = ifMatch.Trim();
            if (cleaned.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned[2..].Trim();
            }
            cleaned = cleaned.Trim('"');

            if (!long.TryParse(cleaned, out var parsedVersion) || parsedVersion < 1)
            {
                throw new BadRequestDomainException(
                    "If-Match header must be a valid positive integer ETag (e.g., \"1\").",
                    "invalid_row_version");
            }

            parsedIfMatch = parsedVersion;
        }

        var updated = await resourceService.UpdateAsync(id, request, parsedIfMatch, ct);
        Response.Headers.ETag = $"\"{updated.RowVersion}\"";
        return Ok(updated);
    }

    [HttpDelete("{id:int}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Deactivate(int id, CancellationToken ct)
    {
        await resourceService.DeactivateAsync(id, ct);
        return NoContent();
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
        Response.Headers.ETag = $"\"{resource.RowVersion}\"";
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
