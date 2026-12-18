namespace ReserveCore.DTOs;

public sealed record CreateAvailabilityRuleRequest(
    DayOfWeek DayOfWeek,
    string OpenTimeUtc,
    string CloseTimeUtc,
    int MinDurationMinutes,
    int MaxDurationMinutes);

public sealed record CreateResourceRequest(
    string Name,
    string Type,
    int Capacity,
    decimal PricePerHour,
    int? CancellationDeadlineMinutes,
    IReadOnlyList<CreateAvailabilityRuleRequest> AvailabilityRules);

public sealed record UpdateResourceRequest(
    string Name,
    string Type,
    int Capacity,
    decimal PricePerHour,
    int CancellationDeadlineMinutes,
    long RowVersion,
    IReadOnlyList<CreateAvailabilityRuleRequest> AvailabilityRules);

public sealed record AvailabilityRuleResponse(
    int Id,
    DayOfWeek DayOfWeek,
    string OpenTimeUtc,
    string CloseTimeUtc,
    int MinDurationMinutes,
    int MaxDurationMinutes);

public sealed record ResourceResponse(
    int Id,
    string Name,
    string Type,
    int Capacity,
    decimal PricePerHour,
    int CancellationDeadlineMinutes,
    bool IsActive,
    long RowVersion,
    DateTime CreatedAtUtc,
    IReadOnlyList<AvailabilityRuleResponse> AvailabilityRules);

public sealed record FreeWindowResponse(
    DateTime StartUtc,
    DateTime EndUtc,
    int DurationMinutes);

public sealed record BookableSlotResponse(
    DateTime StartUtc,
    DateTime EndUtc,
    int DurationMinutes,
    decimal Price);

public sealed record ResourceSlotsResponse(
    int ResourceId,
    string ResourceName,
    DateOnly Date,
    DayOfWeek DayOfWeek,
    decimal PricePerHour,
    IReadOnlyList<FreeWindowResponse> FreeWindows,
    IReadOnlyList<BookableSlotResponse> Slots);
