using System.Net;
using System.Text.Json;

namespace ReserveCore.Tests.Integration;

public sealed class OpenApiAndScalarIntegrationTests : IAsyncLifetime
{
    private readonly ReserveCoreApiFactory _factory = new();
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await _factory.InitializeAsync();
        _client = _factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task OpenApiJson_ContainsTitleBearerSchemeAndIdempotencyHeader()
    {
        var response = await _client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var raw = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);

        Assert.Equal("ReserveCore API", doc.RootElement.GetProperty("info").GetProperty("title").GetString());

        var bearer = doc.RootElement
            .GetProperty("components")
            .GetProperty("securitySchemes")
            .GetProperty("Bearer");

        Assert.Equal("bearer", bearer.GetProperty("scheme").GetString());
        Assert.Equal("JWT", bearer.GetProperty("bearerFormat").GetString());

        var bookingPostParams = doc.RootElement
            .GetProperty("paths")
            .GetProperty("/api/bookings")
            .GetProperty("post")
            .GetProperty("parameters");

        var hasIdempotencyHeader = bookingPostParams.EnumerateArray()
            .Any(p => string.Equals(p.GetProperty("name").GetString(), "Idempotency-Key", StringComparison.OrdinalIgnoreCase));

        Assert.True(hasIdempotencyHeader);
    }

    [Fact]
    public async Task ScalarUi_ReturnsHtmlApiReferencePage()
    {
        var response = await _client.GetAsync("/scalar/v1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("ReserveCore API Reference", html, StringComparison.Ordinal);
    }
}
