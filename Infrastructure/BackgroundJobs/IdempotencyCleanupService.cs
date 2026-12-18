using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ReserveCore.Data;
using ReserveCore.Infrastructure.Time;

namespace ReserveCore.Infrastructure.BackgroundJobs;

public sealed class IdempotencyCleanupService(
    IServiceScopeFactory scopeFactory,
    IOptions<IdempotencyCleanupOptions> options,
    ILogger<IdempotencyCleanupService> logger) : BackgroundService
{
    private readonly IdempotencyCleanupOptions _options = options.Value;

    public static async Task<int> PurgeExpiredKeysAsync(
        AppDbContext db,
        DateTime utcNow,
        int batchSize,
        CancellationToken ct)
    {
        var effectiveBatchSize = Math.Max(1, batchSize);
        var totalDeleted = 0;

        while (true)
        {
            var expiredBatch = await db.IdempotencyKeys
                .Where(k => k.ExpiresAtUtc <= utcNow)
                .OrderBy(k => k.ExpiresAtUtc)
                .Take(effectiveBatchSize)
                .ToListAsync(ct);

            if (expiredBatch.Count == 0)
            {
                break;
            }

            db.IdempotencyKeys.RemoveRange(expiredBatch);
            await db.SaveChangesAsync(ct);
            totalDeleted += expiredBatch.Count;

            if (expiredBatch.Count < effectiveBatchSize)
            {
                break;
            }
        }

        return totalDeleted;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            logger.LogInformation("IdempotencyCleanupService is disabled via configuration.");
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(1, _options.IntervalMinutes));
        using var timer = new PeriodicTimer(interval);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var deleted = await PurgeExpiredKeysAsync(
                    db,
                    UtcTimeHelper.UtcNowMicroseconds(),
                    _options.BatchSize,
                    stoppingToken);

                if (deleted > 0)
                {
                    logger.LogInformation("Purged {Count} expired idempotency keys.", deleted);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to purge expired idempotency keys during scheduled cleanup.");
            }
        }
    }
}
