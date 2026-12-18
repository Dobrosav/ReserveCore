namespace ReserveCore.Infrastructure.Configuration;

public static class DotEnvLoader
{
    private static readonly (string FlatKey, string NestedKey)[] KeyMappings =
    [
        ("JWT_ISSUER", "Jwt__Issuer"),
        ("JWT_AUDIENCE", "Jwt__Audience"),
        ("JWT_KEY", "Jwt__Key"),
        ("JWT_EXPIRY_MINUTES", "Jwt__ExpiryMinutes"),
        ("SEED_ADMIN_EMAIL", "SeedAdmin__Email"),
        ("SEED_ADMIN_PASSWORD", "SeedAdmin__Password"),
        ("SEED_ADMIN_FULLNAME", "SeedAdmin__FullName")
    ];

    public static void LoadFromFile(string? filePath = null)
    {
        var path = filePath ?? Path.Combine(Directory.GetCurrentDirectory(), ".env");
        if (File.Exists(path))
        {
            foreach (var rawLine in File.ReadAllLines(path))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                {
                    continue;
                }

                var separatorIndex = line.IndexOf('=');
                if (separatorIndex <= 0)
                {
                    continue;
                }

                var key = line[..separatorIndex].Trim();
                var value = line[(separatorIndex + 1)..].Trim();

                if ((value.StartsWith('"') && value.EndsWith('"') && value.Length >= 2) ||
                    (value.StartsWith('\'') && value.EndsWith('\'') && value.Length >= 2))
                {
                    value = value[1..^1];
                }

                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
                {
                    Environment.SetEnvironmentVariable(key, value);
                }
            }
        }

        foreach (var (flatKey, nestedKey) in KeyMappings)
        {
            var flatValue = Environment.GetEnvironmentVariable(flatKey);
            if (!string.IsNullOrEmpty(flatValue) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable(nestedKey)))
            {
                Environment.SetEnvironmentVariable(nestedKey, flatValue);
            }
        }
    }

    public static string BuildConnectionStringFromEnv(IConfiguration configuration, bool allowDesignTimePlaceholder = false)
    {
        var configured = configuration.GetConnectionString("DefaultConnection");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        var password = Environment.GetEnvironmentVariable("MYSQL_PASSWORD");
        if (string.IsNullOrWhiteSpace(password))
        {
            if (allowDesignTimePlaceholder)
            {
                return "Server=127.0.0.1;Port=3306;Database=reservecore;Uid=design_time;";
            }

            throw new InvalidOperationException(
                "Database connection is not configured. Set ConnectionStrings__DefaultConnection or MYSQL_PASSWORD in .env.");
        }

        var host = Environment.GetEnvironmentVariable("MYSQL_HOST") ?? "127.0.0.1";
        var port = Environment.GetEnvironmentVariable("MYSQL_PORT") ?? "3306";
        var database = Environment.GetEnvironmentVariable("MYSQL_DATABASE") ?? "reservecore";
        var user = Environment.GetEnvironmentVariable("MYSQL_USER") ?? "reservecore_user";

        return $"Server={host};Port={port};Database={database};Uid={user};Pwd={password};SslMode=Preferred;AllowPublicKeyRetrieval=True;";
    }
}
