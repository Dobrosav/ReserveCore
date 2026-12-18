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

    [Fact]
    public async Task UpdateResource_IfMatchMismatchOrMalformed_Returns400AndWeakETagSucceeds()
    {
        ReserveCoreApiFactory.SetBearerToken(_client, _adminToken);

        var createResp = await _client.PostAsJsonAsync(
            "/api/resources",
            new CreateResourceRequest(
                "Court ETag",
                "TennisCourt",
                4,
                25.00m,
                120,
                [new CreateAvailabilityRuleRequest(DayOfWeek.Monday, "08:00", "20:00", 60, 180)]));
        var resource = (await createResp.Content.ReadFromJsonAsync<ResourceResponse>(ReserveCoreApiFactory.JsonOptions))!;

        var payload = new UpdateResourceRequest(
            "Court ETag Updated",
            "TennisCourt",
            4,
            28.00m,
            120,
            RowVersion: 1,
            [new CreateAvailabilityRuleRequest(DayOfWeek.Monday, "08:00", "20:00", 60, 180)]);

        // If-Match disagrees with payload rowVersion -> 400
        using (var mismatchReq = new HttpRequestMessage(HttpMethod.Put, $"/api/resources/{resource.Id}")
        {
            Content = JsonContent.Create(payload)
        })
        {
            mismatchReq.Headers.TryAddWithoutValidation("If-Match", "\"5\"");
            var mismatchResp = await _client.SendAsync(mismatchReq);
            Assert.Equal(HttpStatusCode.BadRequest, mismatchResp.StatusCode);
            using var doc = JsonDocument.Parse(await mismatchResp.Content.ReadAsStringAsync());
            Assert.Equal("invalid_row_version", doc.RootElement.GetProperty("errorCode").GetString());
        }

        // Malformed If-Match -> 400
        using (var malformedReq = new HttpRequestMessage(HttpMethod.Put, $"/api/resources/{resource.Id}")
        {
            Content = JsonContent.Create(payload)
        })
        {
            malformedReq.Headers.TryAddWithoutValidation("If-Match", "\"not-a-number\"");
            var malformedResp = await _client.SendAsync(malformedReq);
            Assert.Equal(HttpStatusCode.BadRequest, malformedResp.StatusCode);
            using var doc = JsonDocument.Parse(await malformedResp.Content.ReadAsStringAsync());
            Assert.Equal("invalid_row_version", doc.RootElement.GetProperty("errorCode").GetString());
        }

        // Weak ETag W/"1" matching RowVersion = 1 -> 200 OK, RowVersion becomes 2
        using (var weakReq = new HttpRequestMessage(HttpMethod.Put, $"/api/resources/{resource.Id}")
        {
            Content = JsonContent.Create(payload)
        })
        {
            weakReq.Headers.TryAddWithoutValidation("If-Match", "W/\"1\"");
            var weakResp = await _client.SendAsync(weakReq);
            Assert.Equal(HttpStatusCode.OK, weakResp.StatusCode);
            var updated = (await weakResp.Content.ReadFromJsonAsync<ResourceResponse>(ReserveCoreApiFactory.JsonOptions))!;
            Assert.Equal(2L, updated.RowVersion);
        }
    }

    [Fact]
    public async Task UpdateAndDeactivateResource_NonExistentId_Returns404ProblemDetails()
    {
        ReserveCoreApiFactory.SetBearerToken(_client, _adminToken);

        var payload = new UpdateResourceRequest(
            "Ghost Resource",
            "Studio",
            2,
            20.00m,
            120,
            RowVersion: 1,
            [new CreateAvailabilityRuleRequest(DayOfWeek.Monday, "08:00", "20:00", 60, 180)]);

        var putResp = await _client.PutAsJsonAsync("/api/resources/99999", payload);
        Assert.Equal(HttpStatusCode.NotFound, putResp.StatusCode);
        Assert.Equal("application/problem+json", putResp.Content.Headers.ContentType?.MediaType);

        var deleteResp = await _client.DeleteAsync("/api/resources/99999");
        Assert.Equal(HttpStatusCode.NotFound, deleteResp.StatusCode);
        Assert.Equal("application/problem+json", deleteResp.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task GetAdminBookings_InvalidPaginationOrDateRange_Returns400ProblemDetails()
    {
        ReserveCoreApiFactory.SetBearerToken(_client, _adminToken);

        foreach (var query in new[] { "page=0&pageSize=10", "page=1&pageSize=0", "page=1&pageSize=101" })
        {
            var resp = await _client.GetAsync($"/api/bookings?{query}");
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("invalid_pagination", doc.RootElement.GetProperty("errorCode").GetString());
        }

        // Inverted from >= to -> 400 invalid_time_range
        var invertedResp = await _client.GetAsync(
            "/api/bookings?from=2026-12-22T12:00:00Z&to=2026-12-22T10:00:00Z");
        Assert.Equal(HttpStatusCode.BadRequest, invertedResp.StatusCode);
        using (var doc = JsonDocument.Parse(await invertedResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal("invalid_time_range", doc.RootElement.GetProperty("errorCode").GetString());
        }

        // Missing UTC offset -> 400 invalid_time_range
        var localTimeResp = await _client.GetAsync(
            "/api/bookings?from=2026-12-22T10:00:00");
        Assert.Equal(HttpStatusCode.BadRequest, localTimeResp.StatusCode);
        using (var doc = JsonDocument.Parse(await localTimeResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal("invalid_time_range", doc.RootElement.GetProperty("errorCode").GetString());
        }
    }

    [Fact]
    public async Task GetAdminBookings_FiltersByUtcFromToAndUserId()
    {
        ReserveCoreApiFactory.SetBearerToken(_client, _adminToken);
        var createResp = await _client.PostAsJsonAsync(
            "/api/resources",
            new CreateResourceRequest(
                "Filter Room",
                "ConferenceRoom",
                6,
                50.00m,
                120,
                [new CreateAvailabilityRuleRequest(DayOfWeek.Wednesday, "08:00", "20:00", 60, 180)]));
        var resource = (await createResp.Content.ReadFromJsonAsync<ResourceResponse>(ReserveCoreApiFactory.JsonOptions))!;

        var secondUser = await _factory.RegisterUserAsync(_client, "second@example.com", fullName: "Second User");
        var wednesday = ReserveCoreApiFactory.GetFutureDate(DayOfWeek.Wednesday, minDaysAhead: 10);

        // User 1 books 09:00-10:00Z
        ReserveCoreApiFactory.SetBearerToken(_client, _userToken);
        using (var req1 = new HttpRequestMessage(HttpMethod.Post, "/api/bookings")
        {
            Content = JsonContent.Create(new CreateBookingRequest(
                resource.Id,
                $"{wednesday:yyyy-MM-dd}T09:00:00Z",
                $"{wednesday:yyyy-MM-dd}T10:00:00Z"))
        })
        {
            req1.Headers.Add("Idempotency-Key", "filter-u1-0900");
            Assert.Equal(HttpStatusCode.Created, (await _client.SendAsync(req1)).StatusCode);
        }

        // User 2 books 13:00-14:00Z and 16:00-17:00Z
        ReserveCoreApiFactory.SetBearerToken(_client, secondUser.Token);
        foreach (var hour in new[] { 13, 16 })
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/bookings")
            {
                Content = JsonContent.Create(new CreateBookingRequest(
                    resource.Id,
                    $"{wednesday:yyyy-MM-dd}T{hour:D2}:00:00Z",
                    $"{wednesday:yyyy-MM-dd}T{hour + 1:D2}:00:00Z"))
            };
            req.Headers.Add("Idempotency-Key", $"filter-u2-{hour:D2}00");
            Assert.Equal(HttpStatusCode.Created, (await _client.SendAsync(req)).StatusCode);
        }

        // Admin filters by secondUser.User.Id + window [12:00Z, 15:00Z) -> must return only the 13:00-14:00Z booking
        ReserveCoreApiFactory.SetBearerToken(_client, _adminToken);
        var from = Uri.EscapeDataString($"{wednesday:yyyy-MM-dd}T12:00:00Z");
        var to = Uri.EscapeDataString($"{wednesday:yyyy-MM-dd}T15:00:00Z");

        var filtered = await _client.GetFromJsonAsync<PagedResponse<AdminBookingResponse>>(
            $"/api/bookings?userId={secondUser.User.Id}&from={from}&to={to}",
            ReserveCoreApiFactory.JsonOptions);

        Assert.NotNull(filtered);
        Assert.Equal(1, filtered.TotalCount);
        Assert.Single(filtered.Items);
        Assert.Equal("second@example.com", filtered.Items[0].UserEmail);
        Assert.Equal(new DateTime(wednesday.Year, wednesday.Month, wednesday.Day, 13, 0, 0, DateTimeKind.Utc), filtered.Items[0].StartUtc);
    }
}
