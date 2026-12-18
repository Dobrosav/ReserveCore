namespace ReserveCore.Infrastructure.BackgroundJobs;

public sealed class IdempotencyCleanupOptions
{
    public const string SectionName = "IdempotencyCleanup";

    public bool Enabled { get; set; } = true;
    public int IntervalMinutes { get; set; } = 30;
    public int BatchSize { get; set; } = 200;
}
