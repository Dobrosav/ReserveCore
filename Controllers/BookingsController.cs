using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReserveCore.Domain.Enums;
using ReserveCore.DTOs;
using ReserveCore.Infrastructure.Security;
using ReserveCore.Services;

namespace ReserveCore.Controllers;

[ApiController]
[Route("api/bookings")]
[Authorize]
public sealed class BookingsController(BookingService bookingService) : ControllerBase
{
    [HttpPost]
    [ProducesResponseType(typeof(BookingResponse), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        [FromBody] CreateBookingRequest request,
        CancellationToken ct)
    {
        var userId = User.GetUserId();
        var result = await bookingService.CreateBookingAsync(userId, idempotencyKey, request, ct);

        if (result.WasReplayed)
        {
            Response.Headers["X-Idempotency-Replayed"] = "true";
        }

        return new ContentResult
        {
            StatusCode = result.StatusCode,
            ContentType = "application/json",
            Content = result.ResponseJson
        };
    }

    [HttpGet]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(PagedResponse<AdminBookingResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResponse<AdminBookingResponse>>> GetAllForAdmin(
        [FromQuery] int? resourceId,
        [FromQuery] int? userId,
        [FromQuery] BookingStatus? status,
        [FromQuery] string? from,
        [FromQuery] string? to,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var result = await bookingService.GetAdminBookingsAsync(resourceId, userId, status, from, to, page, pageSize, ct);
        return Ok(result);
    }

    [HttpGet("me")]
    [ProducesResponseType(typeof(IReadOnlyList<BookingResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<BookingResponse>>> GetMyBookings(
        [FromQuery] BookingStatus? status,
        CancellationToken ct)
    {
        var userId = User.GetUserId();
        var bookings = await bookingService.GetMyBookingsAsync(userId, status, ct);
        return Ok(bookings);
    }

    [HttpPatch("{id:int}/cancel")]
    [ProducesResponseType(typeof(BookingResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<BookingResponse>> Cancel(int id, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var isAdmin = User.IsInRole(nameof(UserRole.Admin));
        var booking = await bookingService.CancelBookingAsync(id, userId, isAdmin, ct);
        return Ok(booking);
    }
}
