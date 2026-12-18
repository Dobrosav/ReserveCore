using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ReserveCore.Data;
using ReserveCore.DTOs;

namespace ReserveCore.Tests.Integration;

public sealed class ReserveCoreApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string TestAdminEmail = "test-admin@reservecore.test";
    public const string TestAdminPassword = "TestOnlyAdminPass_999!";
    private const string TestJwtKey = "TestOnlyJwtSigningKey_For_AutomatedTests_32Chars!";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(),
        $"reservecore_test_{Guid.NewGuid():N}.db");

    static ReserveCoreApiFactory()
    {
        Environment.SetEnvironmentVariable("Jwt__Issuer", "ReserveCoreTest");
        Environment.SetEnvironmentVariable("Jwt__Audience", "ReserveCoreTestClients");
        Environment.SetEnvironmentVariable("Jwt__Key", TestJwtKey);
        Environment.SetEnvironmentVariable("Jwt__ExpiryMinutes", "120");
        Environment.SetEnvironmentVariable("SeedAdmin__Email", TestAdminEmail);
        Environment.SetEnvironmentVariable("SeedAdmin__Password", TestAdminPassword);
        Environment.SetEnvironmentVariable("SeedAdmin__FullName", "Test Administrator");
        Environment.SetEnvironmentVariable("MYSQL_PASSWORD", "test_only_placeholder");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        builder.ConfigureAppConfiguration((_, configBuilder) =>
        {
            configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = $"Data Source={_dbPath};Default Timeout=10;Pooling=False;",
                ["Jwt:Issuer"] = "ReserveCoreTest",
                ["Jwt:Audience"] = "ReserveCoreTestClients",
                ["Jwt:Key"] = TestJwtKey,
                ["Jwt:ExpiryMinutes"] = "120",
                ["SeedAdmin:Email"] = TestAdminEmail,
                ["SeedAdmin:Password"] = TestAdminPassword,
                ["SeedAdmin:FullName"] = "Test Administrator"
            });
        });

        builder.ConfigureServices(services =>
        {
            var efDescriptors = services
                .Where(d =>
                    d.ServiceType == typeof(DbContextOptions<AppDbContext>) ||
                    d.ServiceType == typeof(DbContextOptions) ||
                    (d.ServiceType.IsGenericType &&
                     d.ServiceType.GetGenericTypeDefinition().Name.Contains("IDbContextOptionsConfiguration", StringComparison.Ordinal)))
                .ToList();

            foreach (var descriptor in efDescriptors)
            {
                services.Remove(descriptor);
            }

            services.AddDbContext<AppDbContext>(options =>
                options.UseSqlite($"Data Source={_dbPath};Default Timeout=10;Pooling=False;"));
        });
    }

    public Task InitializeAsync()
    {
        // Trigger host startup (EnsureCreated + Admin seed)
        using var client = CreateClient();
        return Task.CompletedTask;
    }

    public new Task DisposeAsync()
    {
        Dispose();
        TryDeleteFile(_dbPath);
        TryDeleteFile(_dbPath + "-wal");
        TryDeleteFile(_dbPath + "-shm");
        return Task.CompletedTask;
    }

    public async Task<string> LoginAsAdminAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(TestAdminEmail, TestAdminPassword));

        response.EnsureSuccessStatusCode();
        var auth = await response.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
        return auth!.Token;
    }

    public async Task<AuthResponse> RegisterUserAsync(HttpClient client, string email, string password = "TestUserPass_123!", string fullName = "Test User")
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest(email, password, fullName));

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions))!;
    }

    public static void SetBearerToken(HttpClient client, string token)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public static DateOnly GetFutureDate(DayOfWeek targetDay, int minDaysAhead = 7)
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(minDaysAhead));
        while (date.DayOfWeek != targetDay)
        {
            date = date.AddDays(1);
        }

        return date;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup errors for temp files
        }
    }
}
