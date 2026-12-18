using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReserveCore.Data;
using ReserveCore.Domain.Entities;
using ReserveCore.Infrastructure.BackgroundJobs;
using ReserveCore.Infrastructure.Time;

namespace ReserveCore.Tests.Integration;

public sealed class IdempotencyCleanupTests : IAsyncLifetime
{
    private readonly ReserveCoreApiFactory _factory = new();

    public Task InitializeAsync() => _factory.InitializeAsync();

    public Task DisposeAsync() => _factory.DisposeAsync();

    [Fact]
    public async Task PurgeExpiredKeysAsync_RemovesAllExpiredInBatchesAndKeepsActiveKeys()
    {
        var utcNow = UtcTimeHelper.UtcNowMicroseconds();

        using (var seedScope = _factory.Services.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<AppDbContext>();

            for (var i = 1; i <= 5; i++)
            {
                db.IdempotencyKeys.Add(new IdempotencyKey
                {
                    UserId = 1,
                    Key = $"expired-key-{i}",
                    RequestHash = new string('a', 64),
                    ResponseStatusCode = 201,
                    ResponseBody = "{}",
                    CreatedAtUtc = utcNow.AddHours(-25),
                    ExpiresAtUtc = utcNow.AddMinutes(-10 * i)
                });
            }

            for (var i = 1; i <= 2; i++)
            {
                db.IdempotencyKeys.Add(new IdempotencyKey
                {
                    UserId = 1,
                    Key = $"active-key-{i}",
                    RequestHash = new string('b', 64),
                    ResponseStatusCode = 201,
                    ResponseBody = "{}",
                    CreatedAtUtc = utcNow.AddMinutes(-5),
                    ExpiresAtUtc = utcNow.AddHours(2)
                });
            }

            await db.SaveChangesAsync();
        }

        using (var cleanupScope = _factory.Services.CreateScope())
        {
            var db = cleanupScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var deleted = await IdempotencyCleanupService.PurgeExpiredKeysAsync(db, utcNow, batchSize: 2, CancellationToken.None);

            Assert.Equal(5, deleted);

            var remaining = await db.IdempotencyKeys.AsNoTracking().OrderBy(k => k.Key).ToListAsync();
            Assert.Equal(2, remaining.Count);
            Assert.Equal(["active-key-1", "active-key-2"], remaining.Select(k => k.Key).ToArray());
        }
    }
}
