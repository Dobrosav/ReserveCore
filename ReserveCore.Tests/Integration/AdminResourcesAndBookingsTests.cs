using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ReserveCore.Domain.Enums;
using ReserveCore.DTOs;

namespace ReserveCore.Tests.Integration;

public sealed class AdminResourcesAndBookingsTests : IAsyncLifetime
{
    private readonly ReserveCoreApiFactory _factory = new();
    private HttpClient _client = null!;
    private string _adminToken = string.Empty;
    private string _userToken = string.Empty;

    public async Task InitializeAsync()
    {
        await _factory.InitializeAsync();
        _client = _factory.CreateClient();
        _adminToken = await _factory.LoginAsAdminAsync(_client);

        var userAuth = await _factory.RegisterUserAsync(_client, "member@example.com", fullName: "Member User");
        _userToken = userAuth.Token;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task UpdateResource_IncrementsRowVersionAndRejectsStaleRowVersionWith409()
    {
        ReserveCoreApiFactory.SetBearerToken(_client, _adminToken);

        var createResp = await _client.PostAsJsonAsync(
            "/api/resources",
            new CreateResourceRequest(
                "Court 1",
                "TennisCourt",
                4,
                25.00m,
                120,
                [new CreateAvailabilityRuleRequest(DayOfWeek.Monday, "08:00", "20:00", 60, 180)]));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = (await createResp.Content.ReadFromJsonAsync<ResourceResponse>(ReserveCoreApiFactory.JsonOptions))!;
        Assert.Equal(1L, created.RowVersion);

        // First update with matching RowVersion = 1 & If-Match: "1" -> succeeds and increments to 2
        var updatePayload = new UpdateResourceRequest(
            "Court 1 Pro",
            "TennisCourt",
            4,
            35.00m,
            90,
            RowVersion: 1,
            [
                new CreateAvailabilityRuleRequest(DayOfWeek.Monday, "07:00", "22:00", 60, 180),
                new CreateAvailabilityRuleRequest(DayOfWeek.Tuesday, "07:00", "22:00", 60, 180)
            ]);

        using var updateReq = new HttpRequestMessage(HttpMethod.Put, $"/api/resources/{created.Id}")
        {
            Content = JsonContent.Create(updatePayload)
        };
        updateReq.Headers.Add("If-Match", "\"1\"");

        var updateResp = await _client.SendAsync(updateReq);
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        Assert.Equal("\"2\"", updateResp.Headers.ETag?.Tag);

        var updated = (await updateResp.Content.ReadFromJsonAsync<ResourceResponse>(ReserveCoreApiFactory.JsonOptions))!;
        Assert.Equal("Court 1 Pro", updated.Name);
        Assert.Equal(35.00m, updated.PricePerHour);
        Assert.Equal(2L, updated.RowVersion);
        Assert.Equal(2, updated.AvailabilityRules.Count);

        // Second update with stale RowVersion = 1 -> 409 Conflict (concurrency_conflict)
        var staleResp = await _client.PutAsJsonAsync($"/api/resources/{created.Id}", updatePayload);
        Assert.Equal(HttpStatusCode.Conflict, staleResp.StatusCode);
        using var doc = JsonDocument.Parse(await staleResp.Content.ReadAsStringAsync());
        Assert.Equal("concurrency_conflict", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task DeactivateResource_BlockedWhenUpcomingBookingExists_SucceedsAfterCancel()
    {
        ReserveCoreApiFactory.SetBearerToken(_client, _adminToken);

        var createResp = await _client.PostAsJsonAsync(
            "/api/resources",
            new CreateResourceRequest(
                "Studio Beta",
                "Studio",
                4,
                40.00m,
                120,
                [new CreateAvailabilityRuleRequest(DayOfWeek.Monday, "08:00", "20:00", 60, 180)]));
        var resource = (await createResp.Content.ReadFromJsonAsync<ResourceResponse>(ReserveCoreApiFactory.JsonOptions))!;

        // Create an upcoming confirmed booking
        ReserveCoreApiFactory.SetBearerToken(_client, _userToken);
        var monday = ReserveCoreApiFactory.GetFutureDate(DayOfWeek.Monday, minDaysAhead: 10);
        using var bookReq = new HttpRequestMessage(HttpMethod.Post, "/api/bookings")
        {
            Content = JsonContent.Create(new CreateBookingRequest(
                resource.Id,
                $"{monday:yyyy-MM-dd}T10:00:00Z",
                $"{monday:yyyy-MM-dd}T11:00:00Z"))
        };
        bookReq.Headers.Add("Idempotency-Key", "deactivate-guard-key-1");
        var bookResp = await _client.SendAsync(bookReq);
        Assert.Equal(HttpStatusCode.Created, bookResp.StatusCode);
        var booking = (await bookResp.Content.ReadFromJsonAsync<BookingResponse>(ReserveCoreApiFactory.JsonOptions))!;

        // Admin tries to deactivate -> 409 Conflict (resource_has_active_bookings)
        ReserveCoreApiFactory.SetBearerToken(_client, _adminToken);
        var blockedDelete = await _client.DeleteAsync($"/api/resources/{resource.Id}");
        Assert.Equal(HttpStatusCode.Conflict, blockedDelete.StatusCode);
        using (var doc = JsonDocument.Parse(await blockedDelete.Content.ReadAsStringAsync()))
        {
            Assert.Equal("resource_has_active_bookings", doc.RootElement.GetProperty("errorCode").GetString());
        }

        // Admin cancels the booking, then deactivates the resource -> 204 No Content
        var cancelResp = await _client.PatchAsync($"/api/bookings/{booking.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);

        var okDelete = await _client.DeleteAsync($"/api/resources/{resource.Id}");
        Assert.Equal(HttpStatusCode.NoContent, okDelete.StatusCode);

        // Subsequent GET returns 404 Not Found
        var getDeleted = await _client.GetAsync($"/api/resources/{resource.Id}");
        Assert.Equal(HttpStatusCode.NotFound, getDeleted.StatusCode);
    }

    [Fact]
    public async Task GetAdminBookings_EnforcesAdminRoleAndSupportsPaginationAndFilters()
    {
        // Regular user -> 403 Forbidden
        ReserveCoreApiFactory.SetBearerToken(_client, _userToken);
        var forbiddenResp = await _client.GetAsync("/api/bookings?page=1&pageSize=10");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenResp.StatusCode);

        // Create resource + 3 bookings across different hours
        ReserveCoreApiFactory.SetBearerToken(_client, _adminToken);
        var createResp = await _client.PostAsJsonAsync(
            "/api/resources",
            new CreateResourceRequest(
                "Room Paged",
                "ConferenceRoom",
                8,
                60.00m,
                120,
                [new CreateAvailabilityRuleRequest(DayOfWeek.Tuesday, "08:00", "20:00", 60, 180)]));
        var resource = (await createResp.Content.ReadFromJsonAsync<ResourceResponse>(ReserveCoreApiFactory.JsonOptions))!;

        ReserveCoreApiFactory.SetBearerToken(_client, _userToken);
        var tuesday = ReserveCoreApiFactory.GetFutureDate(DayOfWeek.Tuesday, minDaysAhead: 10);
        for (var hour = 9; hour <= 11; hour++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/bookings")
            {
                Content = JsonContent.Create(new CreateBookingRequest(
                    resource.Id,
                    $"{tuesday:yyyy-MM-dd}T{hour:D2}:00:00Z",
                    $"{tuesday:yyyy-MM-dd}T{hour + 1:D2}:00:00Z"))
            };
            req.Headers.Add("Idempotency-Key", $"paged-booking-{hour}");
            var resp = await _client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        }

        // Admin queries page 1 with pageSize=2
        ReserveCoreApiFactory.SetBearerToken(_client, _adminToken);
        var page1 = await _client.GetFromJsonAsync<PagedResponse<AdminBookingResponse>>(
            $"/api/bookings?resourceId={resource.Id}&status=Confirmed&page=1&pageSize=2",
            ReserveCoreApiFactory.JsonOptions);

        Assert.NotNull(page1);
        Assert.Equal(3, page1.TotalCount);
        Assert.Equal(2, page1.TotalPages);
        Assert.Equal(2, page1.Items.Count);
        Assert.All(page1.Items, item =>
        {
            Assert.Equal("member@example.com", item.UserEmail);
            Assert.Equal(BookingStatus.Confirmed, item.Status);
        });

        var page2 = await _client.GetFromJsonAsync<PagedResponse<AdminBookingResponse>>(
            $"/api/bookings?resourceId={resource.Id}&status=Confirmed&page=2&pageSize=2",
            ReserveCoreApiFactory.JsonOptions);

        Assert.NotNull(page2);
        Assert.Single(page2.Items);
    }
}
