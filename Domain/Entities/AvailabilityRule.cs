namespace ReserveCore.Domain.Entities;

public sealed class AvailabilityRule
{
    public int Id { get; set; }
    public int ResourceId { get; set; }
    public Resource Resource { get; set; } = null!;
    public DayOfWeek DayOfWeek { get; set; }
    public TimeSpan OpenTimeUtc { get; set; }
    public TimeSpan CloseTimeUtc { get; set; }
    public int MinDurationMinutes { get; set; }
    public int MaxDurationMinutes { get; set; }
}
