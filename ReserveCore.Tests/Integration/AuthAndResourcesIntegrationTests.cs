using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReserveCore.DTOs;

namespace ReserveCore.Tests.Integration;

public sealed class AuthAndResourcesIntegrationTests : IAsyncLifetime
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
    public async Task HealthEndpoint_ReturnsOkHealthy()
    {
        var response = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Register_DuplicateEmail_Returns409ProblemDetails()
    {
        var first = await _client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("ana@example.com", "TestUserPass_123!", "Ana Anic"));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var duplicate = await _client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest("ANA@example.com", "TestUserPass_123!", "Ana Duplicate"));

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("application/problem+json", duplicate.Content.Headers.ContentType?.MediaType);

        using var doc = JsonDocument.Parse(await duplicate.Content.ReadAsStringAsync());
        Assert.Equal(409, doc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("email_already_exists", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task Login_InvalidPassword_Returns401ProblemDetails()
    {
        var response = await _client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(ReserveCoreApiFactory.TestAdminEmail, "WrongPassword_999!"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task CreateResource_RequiresAdminRole_Returns401And403()
    {
        var payload = new CreateResourceRequest(
            "Court A",
            "TennisCourt",
            4,
            25.00m,
            120,
            [new CreateAvailabilityRuleRequest(DayOfWeek.Monday, "08:00", "20:00", 60, 180)]);

        // Anonymous -> 401
        var anonResp = await _client.PostAsJsonAsync("/api/resources", payload);
        Assert.Equal(HttpStatusCode.Unauthorized, anonResp.StatusCode);
        Assert.Equal("application/problem+json", anonResp.Content.Headers.ContentType?.MediaType);

        // Regular User -> 403
        var userAuth = await _factory.RegisterUserAsync(_client, "regular@example.com");
        ReserveCoreApiFactory.SetBearerToken(_client, userAuth.Token);

        var userResp = await _client.PostAsJsonAsync("/api/resources", payload);
        Assert.Equal(HttpStatusCode.Forbidden, userResp.StatusCode);
        Assert.Equal("application/problem+json", userResp.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task CreateResource_OverlappingRulesOnSameDay_Returns400ProblemDetails()
    {
        var adminToken = await _factory.LoginAsAdminAsync(_client);
        ReserveCoreApiFactory.SetBearerToken(_client, adminToken);

        var invalid = new CreateResourceRequest(
            "Studio 1",
            "Studio",
            6,
            40.00m,
            120,
            [
                new CreateAvailabilityRuleRequest(DayOfWeek.Monday, "08:00", "14:00", 60, 180),
                new CreateAvailabilityRuleRequest(DayOfWeek.Monday, "13:00", "18:00", 60, 180)
            ]);

        var response = await _client.PostAsJsonAsync("/api/resources", invalid);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task SearchAvailableResourcesAndSlots_DynamicallyReflectBookingsAndCancellation()
    {
        var adminToken = await _factory.LoginAsAdminAsync(_client);
        ReserveCoreApiFactory.SetBearerToken(_client, adminToken);

        var createResp = await _client.PostAsJsonAsync(
            "/api/resources",
            new CreateResourceRequest(
                "Conference Room A",
                "ConferenceRoom",
                10,
                50.00m,
                120,
                [new CreateAvailabilityRuleRequest(DayOfWeek.Monday, "09:00", "12:00", 60, 120)]));

        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var resource = (await createResp.Content.ReadFromJsonAsync<ResourceResponse>(ReserveCoreApiFactory.JsonOptions))!;

        var monday = ReserveCoreApiFactory.GetFutureDate(DayOfWeek.Monday, minDaysAhead: 10);
        var from = $"{monday:yyyy-MM-dd}T10:00:00Z";
        var to = $"{monday:yyyy-MM-dd}T11:00:00Z";

        // Before booking: resource is available in [10:00, 11:00) and has 3 one-hour slots
        var beforeList = await _client.GetFromJsonAsync<List<ResourceResponse>>(
            $"/api/resources?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}",
            ReserveCoreApiFactory.JsonOptions);
        Assert.Single(beforeList!, r => r.Id == resource.Id);

        var beforeSlots = await _client.GetFromJsonAsync<ResourceSlotsResponse>(
            $"/api/resources/{resource.Id}/slots?date={monday:yyyy-MM-dd}",
            ReserveCoreApiFactory.JsonOptions);
        Assert.Equal(3, beforeSlots!.Slots.Count);

        // Book [10:00, 11:00)
        var userAuth = await _factory.RegisterUserAsync(_client, "booker@example.com");
        ReserveCoreApiFactory.SetBearerToken(_client, userAuth.Token);

        using var bookReq = new HttpRequestMessage(HttpMethod.Post, "/api/bookings")
        {
            Content = JsonContent.Create(new CreateBookingRequest(resource.Id, from, to))
        };
        bookReq.Headers.Add("Idempotency-Key", "slot-reflection-key-1");

        var bookResp = await _client.SendAsync(bookReq);
        Assert.Equal(HttpStatusCode.Created, bookResp.StatusCode);
        var booking = (await bookResp.Content.ReadFromJsonAsync<BookingResponse>(ReserveCoreApiFactory.JsonOptions))!;

        // After booking: resource is NOT returned for [10:00, 11:00), and only 2 slots remain ([09:00,10:00) and [11:00,12:00))
        var afterList = await _client.GetFromJsonAsync<List<ResourceResponse>>(
            $"/api/resources?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}",
            ReserveCoreApiFactory.JsonOptions);
        Assert.Empty(afterList!);

        var afterSlots = await _client.GetFromJsonAsync<ResourceSlotsResponse>(
            $"/api/resources/{resource.Id}/slots?date={monday:yyyy-MM-dd}",
            ReserveCoreApiFactory.JsonOptions);
        Assert.Equal(2, afterSlots!.Slots.Count);
        Assert.Equal(2, afterSlots.FreeWindows.Count);

        // Cancel booking -> slot becomes available again
        var cancelResp = await _client.PatchAsync($"/api/bookings/{booking.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);

        var restoredSlots = await _client.GetFromJsonAsync<ResourceSlotsResponse>(
            $"/api/resources/{resource.Id}/slots?date={monday:yyyy-MM-dd}",
            ReserveCoreApiFactory.JsonOptions);
        Assert.Equal(3, restoredSlots!.Slots.Count);
    }
}
