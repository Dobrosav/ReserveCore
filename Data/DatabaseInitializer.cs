using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ReserveCore.Domain.Entities;
using ReserveCore.Domain.Enums;

namespace ReserveCore.Data;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(IServiceProvider serviceProvider, ILogger logger, CancellationToken ct = default)
    {
        const int maxAttempts = 10;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                using var scope = serviceProvider.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
                var passwordHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();

                if (db.Database.ProviderName?.Contains("MySql", StringComparison.OrdinalIgnoreCase) == true)
                {
                    await db.Database.MigrateAsync(ct);
                }
                else
                {
                    await db.Database.EnsureCreatedAsync(ct);
                }

                var hasAdmin = await db.Users.AnyAsync(u => u.Role == UserRole.Admin, ct);
                if (!hasAdmin)
                {
                    var email = (configuration["SeedAdmin:Email"] ?? "admin@reservecore.local").Trim().ToLowerInvariant();
                    var password = configuration["SeedAdmin:Password"];
                    if (string.IsNullOrWhiteSpace(password))
                    {
                        throw new InvalidOperationException("SeedAdmin:Password (SEED_ADMIN_PASSWORD in .env) must be configured to seed the initial Admin user.");
                    }
                    var fullName = (configuration["SeedAdmin:FullName"] ?? "System Administrator").Trim();

                    var now = DateTime.UtcNow;
                    var utcNow = new DateTime(now.Ticks - (now.Ticks % 10), DateTimeKind.Utc);

                    var admin = new User
                    {
                        Email = email,
                        FullName = fullName,
                        Role = UserRole.Admin,
                        CreatedAtUtc = utcNow
                    };
                    admin.PasswordHash = passwordHasher.HashPassword(admin, password);

                    db.Users.Add(admin);
                    await db.SaveChangesAsync(ct);
                    logger.LogInformation("Seeded default Admin user ({Email}).", email);
                }

                logger.LogInformation("Database migrations applied and verified successfully.");
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts)
            {
                logger.LogWarning(ex, "Database initialization attempt {Attempt}/{MaxAttempts} failed. Retrying in 3s...", attempt, maxAttempts);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Could not connect to MySQL or apply migrations. Make sure the MySQL container is running (`docker compose up -d`).");
                return;
            }
        }
    }
}
