using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReserveCore.Domain.Enums;
using ReserveCore.DTOs;

namespace ReserveCore.Tests.Integration;

public sealed class BookingsConcurrencyAndIdempotencyTests : IAsyncLifetime
{
    private readonly ReserveCoreApiFactory _factory = new();
    private HttpClient _client = null!;
    private int _resourceId;
    private string _userToken = string.Empty;

    public async Task InitializeAsync()
    {
        await _factory.InitializeAsync();
        _client = _factory.CreateClient();

        var adminToken = await _factory.LoginAsAdminAsync(_client);
        ReserveCoreApiFactory.SetBearerToken(_client, adminToken);

        var allDaysRules = Enum.GetValues<DayOfWeek>()
            .Select(day => new CreateAvailabilityRuleRequest(day, "08:00", "22:00", 60, 180))
            .ToList();

        var resourceResp = await _client.PostAsJsonAsync(
            "/api/resources",
            new CreateResourceRequest("Tennis Court 1", "TennisCourt", 4, 30.00m, 120, allDaysRules));
        resourceResp.EnsureSuccessStatusCode();

        var resource = (await resourceResp.Content.ReadFromJsonAsync<ResourceResponse>(ReserveCoreApiFactory.JsonOptions))!;
        _resourceId = resource.Id;

        var userAuth = await _factory.RegisterUserAsync(_client, "player1@example.com", fullName: "Player One");
        _userToken = userAuth.Token;
        ReserveCoreApiFactory.SetBearerToken(_client, _userToken);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task CreateBooking_MissingIdempotencyKey_Returns400ProblemDetails()
    {
        var day = ReserveCoreApiFactory.GetFutureDate(DayOfWeek.Tuesday, minDaysAhead: 10);
        var resp = await _client.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest(_resourceId, $"{day:yyyy-MM-dd}T10:00:00Z", $"{day:yyyy-MM-dd}T11:00:00Z"));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.Equal("application/problem+json", resp.Content.Headers.ContentType?.MediaType);

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal("missing_idempotency_key", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task CreateBooking_NonExistentResource_Returns404ProblemDetails()
    {
        var day = ReserveCoreApiFactory.GetFutureDate(DayOfWeek.Tuesday, minDaysAhead: 10);
        using var req = BuildBookingRequest(99999, $"{day:yyyy-MM-dd}T10:00:00Z", $"{day:yyyy-MM-dd}T11:00:00Z", "missing-resource-key");
        var resp = await _client.SendAsync(req);

        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
        Assert.Equal("application/problem+json", resp.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task CreateBooking_HalfOpenAdjacentSlotsSucceed_OverlappingReturns409()
    {
        var day = ReserveCoreApiFactory.GetFutureDate(DayOfWeek.Wednesday, minDaysAhead: 10);

        // [10:00, 11:00)
        using var req1 = BuildBookingRequest(_resourceId, $"{day:yyyy-MM-dd}T10:00:00Z", $"{day:yyyy-MM-dd}T11:00:00Z", "half-open-1");
        var resp1 = await _client.SendAsync(req1);
        Assert.Equal(HttpStatusCode.Created, resp1.StatusCode);

        // [11:00, 12:00) directly adjacent -> must succeed
        using var req2 = BuildBookingRequest(_resourceId, $"{day:yyyy-MM-dd}T11:00:00Z", $"{day:yyyy-MM-dd}T12:00:00Z", "half-open-2");
        var resp2 = await _client.SendAsync(req2);
        Assert.Equal(HttpStatusCode.Created, resp2.StatusCode);

        // [10:30, 11:30) overlaps both -> must return 409 Conflict
        using var req3 = BuildBookingRequest(_resourceId, $"{day:yyyy-MM-dd}T10:30:00Z", $"{day:yyyy-MM-dd}T11:30:00Z", "half-open-overlap");
        var resp3 = await _client.SendAsync(req3);
        Assert.Equal(HttpStatusCode.Conflict, resp3.StatusCode);
        Assert.Equal("application/problem+json", resp3.Content.Headers.ContentType?.MediaType);

        using var doc = JsonDocument.Parse(await resp3.Content.ReadAsStringAsync());
        Assert.Equal("slot_already_booked", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task CreateBooking_IdempotencyReplayReturnsSame201_AndDifferentPayloadReturns422()
    {
        var day = ReserveCoreApiFactory.GetFutureDate(DayOfWeek.Thursday, minDaysAhead: 10);
        const string key = "idem-test-key-42";

        using var firstReq = BuildBookingRequest(_resourceId, $"{day:yyyy-MM-dd}T14:00:00Z", $"{day:yyyy-MM-dd}T15:00:00Z", key);
        var firstResp = await _client.SendAsync(firstReq);
        Assert.Equal(HttpStatusCode.Created, firstResp.StatusCode);
        var firstBooking = (await firstResp.Content.ReadFromJsonAsync<BookingResponse>(ReserveCoreApiFactory.JsonOptions))!;

        // Identical retry -> must return original 201 and same booking ID, NOT 409
        using var replayReq = BuildBookingRequest(_resourceId, $"{day:yyyy-MM-dd}T14:00:00Z", $"{day:yyyy-MM-dd}T15:00:00Z", key);
        var replayResp = await _client.SendAsync(replayReq);
        Assert.Equal(HttpStatusCode.Created, replayResp.StatusCode);
        Assert.True(replayResp.Headers.TryGetValues("X-Idempotency-Replayed", out var replayedValues));
        Assert.Contains("true", replayedValues);

        var replayedBooking = (await replayResp.Content.ReadFromJsonAsync<BookingResponse>(ReserveCoreApiFactory.JsonOptions))!;
        Assert.Equal(firstBooking.Id, replayedBooking.Id);

        // Same key with DIFFERENT payload -> 422 Unprocessable Entity
        using var mismatchReq = BuildBookingRequest(_resourceId, $"{day:yyyy-MM-dd}T15:00:00Z", $"{day:yyyy-MM-dd}T16:00:00Z", key);
        var mismatchResp = await _client.SendAsync(mismatchReq);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatchResp.StatusCode);
        Assert.Equal("application/problem+json", mismatchResp.Content.Headers.ContentType?.MediaType);

        using var doc = JsonDocument.Parse(await mismatchResp.Content.ReadAsStringAsync());
        Assert.Equal("idempotency_key_mismatch", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task CreateBooking_ParallelRequestsForSameSlot_OnlyOneSucceedsRestGet409()
    {
        var day = ReserveCoreApiFactory.GetFutureDate(DayOfWeek.Friday, minDaysAhead: 10);
        var start = $"{day:yyyy-MM-dd}T16:00:00Z";
        var end = $"{day:yyyy-MM-dd}T17:00:00Z";

        const int parallelCount = 6;
        var tasks = Enumerable.Range(0, parallelCount).Select(async i =>
        {
            using var client = _factory.CreateClient();
            ReserveCoreApiFactory.SetBearerToken(client, _userToken);
            using var req = BuildBookingRequest(_resourceId, start, end, $"parallel-key-{i}");
            return await client.SendAsync(req);
        });

        var responses = await Task.WhenAll(tasks);

        var createdCount = responses.Count(r => r.StatusCode == HttpStatusCode.Created);
        var conflictCount = responses.Count(r => r.StatusCode == HttpStatusCode.Conflict);

        Assert.Equal(1, createdCount);
        Assert.Equal(parallelCount - 1, conflictCount);

        var myBookings = await _client.GetFromJsonAsync<List<BookingResponse>>("/api/bookings/me", ReserveCoreApiFactory.JsonOptions);
        Assert.Single(myBookings!, b => b.StartUtc == DateTime.Parse(start).ToUniversalTime() && b.Status == BookingStatus.Confirmed);
    }

    [Fact]
    public async Task CancelBooking_EnforcesOwnershipAlreadyCancelledAndDeadlineRules()
    {
        // Create a resource with a 48-hour cancellation deadline so tomorrow 10:00Z is always inside the no-cancel window
        var adminToken = await _factory.LoginAsAdminAsync(_client);
        ReserveCoreApiFactory.SetBearerToken(_client, adminToken);

        var allDaysRules = Enum.GetValues<DayOfWeek>()
            .Select(day => new CreateAvailabilityRuleRequest(day, "08:00", "22:00", 60, 180))
            .ToList();

        var strictResResp = await _client.PostAsJsonAsync(
            "/api/resources",
            new CreateResourceRequest("Strict Studio", "Studio", 2, 40.00m, 48 * 60, allDaysRules));
        strictResResp.EnsureSuccessStatusCode();
        var strictResource = (await strictResResp.Content.ReadFromJsonAsync<ResourceResponse>(ReserveCoreApiFactory.JsonOptions))!;

        // Switch back to Player One
        ReserveCoreApiFactory.SetBearerToken(_client, _userToken);

        // 1) Book strict resource for tomorrow 10:00-11:00Z (inside 48h deadline)
        var tomorrow = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1));
        using var strictBookReq = BuildBookingRequest(
            strictResource.Id,
            $"{tomorrow:yyyy-MM-dd}T10:00:00Z",
            $"{tomorrow:yyyy-MM-dd}T11:00:00Z",
            "strict-cancel-book-1");
        var strictBookResp = await _client.SendAsync(strictBookReq);
        Assert.Equal(HttpStatusCode.Created, strictBookResp.StatusCode);
        var strictBooking = (await strictBookResp.Content.ReadFromJsonAsync<BookingResponse>(ReserveCoreApiFactory.JsonOptions))!;

        // Trying to cancel inside deadline -> 409 Conflict (cancellation_deadline_passed)
        var lateCancelResp = await _client.PatchAsync($"/api/bookings/{strictBooking.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.Conflict, lateCancelResp.StatusCode);
        using (var doc = JsonDocument.Parse(await lateCancelResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal("cancellation_deadline_passed", doc.RootElement.GetProperty("errorCode").GetString());
        }

        // 2) Book normal resource 10 days ahead -> cancel succeeds, second cancel -> 409, other user -> 403
        var futureDay = ReserveCoreApiFactory.GetFutureDate(DayOfWeek.Saturday, minDaysAhead: 10);
        using var futureBookReq = BuildBookingRequest(
            _resourceId,
            $"{futureDay:yyyy-MM-dd}T10:00:00Z",
            $"{futureDay:yyyy-MM-dd}T11:00:00Z",
            "future-cancel-book-1");
        var futureBookResp = await _client.SendAsync(futureBookReq);
        Assert.Equal(HttpStatusCode.Created, futureBookResp.StatusCode);
        var futureBooking = (await futureBookResp.Content.ReadFromJsonAsync<BookingResponse>(ReserveCoreApiFactory.JsonOptions))!;

        // Another user trying to cancel Player One's booking -> 403 Forbidden
        var otherUser = await _factory.RegisterUserAsync(_client, "other@example.com", fullName: "Other User");
        ReserveCoreApiFactory.SetBearerToken(_client, otherUser.Token);
        var forbiddenResp = await _client.PatchAsync($"/api/bookings/{futureBooking.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenResp.StatusCode);

        // Owner cancels -> 200 OK
        ReserveCoreApiFactory.SetBearerToken(_client, _userToken);
        var okCancelResp = await _client.PatchAsync($"/api/bookings/{futureBooking.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, okCancelResp.StatusCode);
        var cancelled = (await okCancelResp.Content.ReadFromJsonAsync<BookingResponse>(ReserveCoreApiFactory.JsonOptions))!;
        Assert.Equal(BookingStatus.Cancelled, cancelled.Status);
        Assert.NotNull(cancelled.CancelledAtUtc);

        // Cancelling again -> 409 Conflict (booking_already_cancelled)
        var doubleCancelResp = await _client.PatchAsync($"/api/bookings/{futureBooking.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.Conflict, doubleCancelResp.StatusCode);
        using (var doc = JsonDocument.Parse(await doubleCancelResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal("booking_already_cancelled", doc.RootElement.GetProperty("errorCode").GetString());
        }
    }

    private static HttpRequestMessage BuildBookingRequest(int resourceId, string startUtc, string endUtc, string idempotencyKey)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/bookings")
        {
            Content = JsonContent.Create(new CreateBookingRequest(resourceId, startUtc, endUtc))
        };
        req.Headers.Add("Idempotency-Key", idempotencyKey);
        return req;
    }
}
