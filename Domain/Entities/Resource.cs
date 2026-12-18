namespace ReserveCore.Domain.Entities;

public sealed class Resource
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public int Capacity { get; set; }
    public decimal PricePerHour { get; set; }
    public int CancellationDeadlineMinutes { get; set; } = 120;
    public bool IsActive { get; set; } = true;
    public long RowVersion { get; set; } = 1;
    public DateTime CreatedAtUtc { get; set; }

    public ICollection<AvailabilityRule> AvailabilityRules { get; set; } = new List<AvailabilityRule>();
    public ICollection<Booking> Bookings { get; set; } = new List<Booking>();
}
