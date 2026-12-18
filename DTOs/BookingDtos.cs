using ReserveCore.Domain.Enums;

namespace ReserveCore.DTOs;

public sealed record CreateBookingRequest(
    int ResourceId,
    string StartUtc,
    string EndUtc);

public sealed record BookingResponse(
    int Id,
    int ResourceId,
    string ResourceName,
    string ResourceType,
    int UserId,
    DateTime StartUtc,
    DateTime EndUtc,
    decimal TotalPrice,
    BookingStatus Status,
    DateTime CreatedAtUtc,
    DateTime? CancelledAtUtc,
    DateTime CancellationDeadlineUtc,
    bool IsUpcoming);

public sealed record BookingCommandResult(
    int StatusCode,
    string ResponseJson,
    bool WasReplayed);

public sealed record AdminBookingResponse(
    int Id,
    int ResourceId,
    string ResourceName,
    string ResourceType,
    int UserId,
    string UserEmail,
    string UserFullName,
    DateTime StartUtc,
    DateTime EndUtc,
    decimal TotalPrice,
    BookingStatus Status,
    DateTime CreatedAtUtc,
    DateTime? CancelledAtUtc,
    DateTime CancellationDeadlineUtc,
    bool IsUpcoming);

public sealed record PagedResponse<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);
