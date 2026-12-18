using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ReserveCore.Data;
using ReserveCore.Domain.Entities;
using ReserveCore.Domain.Enums;
using ReserveCore.Domain.Exceptions;
using ReserveCore.DTOs;
using ReserveCore.Infrastructure.Time;

namespace ReserveCore.Services;

public sealed class BookingService(AppDbContext db)
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string GetResourceLockSql(string? providerName)
    {
        if (providerName is null || providerName.Contains("MySql", StringComparison.OrdinalIgnoreCase))
        {
            return "SELECT Id FROM Resources WHERE Id = @resourceId FOR UPDATE;";
        }

        return "UPDATE Resources SET RowVersion = RowVersion WHERE Id = @resourceId; SELECT Id FROM Resources WHERE Id = @resourceId;";
    }

    public async Task<BookingCommandResult> CreateBookingAsync(
        int userId,
        string? rawIdempotencyKey,
        CreateBookingRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawIdempotencyKey))
        {
            throw new BadRequestDomainException("The 'Idempotency-Key' header is required for creating a booking.", "missing_idempotency_key");
        }

        var idempotencyKey = rawIdempotencyKey.Trim();
        if (idempotencyKey.Length > 128)
        {
            throw new BadRequestDomainException("The 'Idempotency-Key' header must be at most 128 characters.", "invalid_idempotency_key");
        }

        var utcNow = UtcTimeHelper.UtcNowMicroseconds();
        var hasValidStart = UtcTimeHelper.TryParseStrictUtc(request.StartUtc, out var parsedStartUtc);
        var hasValidEnd = UtcTimeHelper.TryParseStrictUtc(request.EndUtc, out var parsedEndUtc);

        var canonicalPayload = hasValidStart && hasValidEnd
            ? $"{userId}|{request.ResourceId}|{parsedStartUtc:O}|{parsedEndUtc:O}"
            : $"{userId}|{request.ResourceId}|raw:{request.StartUtc?.Trim()}|raw:{request.EndUtc?.Trim()}";

        var requestHash = ComputeSha256Hex(canonicalPayload);

        // Fast-path idempotency check before acquiring DB locks
        var fastPathRecord = await db.IdempotencyKeys
            .AsNoTracking()
            .SingleOrDefaultAsync(k => k.UserId == userId && k.Key == idempotencyKey, ct);

        if (fastPathRecord is not null && fastPathRecord.ExpiresAtUtc > utcNow)
        {
            if (!string.Equals(fastPathRecord.RequestHash, requestHash, StringComparison.Ordinal))
            {
                throw new UnprocessableDomainException(
                    "The provided Idempotency-Key was already used with a different request payload.");
            }

            return new BookingCommandResult(fastPathRecord.ResponseStatusCode, fastPathRecord.ResponseBody, WasReplayed: true);
        }

        // Strict time validation
        var startUtc = UtcTimeHelper.ParseStrictUtc(request.StartUtc, "startUtc");
        var endUtc = UtcTimeHelper.ParseStrictUtc(request.EndUtc, "endUtc");
        var dayWindow = UtcTimeHelper.ValidateSingleUtcDayWindow(startUtc, endUtc);

        if (startUtc <= utcNow)
        {
            throw new BadRequestDomainException("Bookings must start in the future (UTC).", "invalid_time_range");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            // Clean up expired idempotency key for this (UserId, Key) if present
            var expiredKey = await db.IdempotencyKeys
                .SingleOrDefaultAsync(k => k.UserId == userId && k.Key == idempotencyKey && k.ExpiresAtUtc <= utcNow, ct);
            if (expiredKey is not null)
            {
                db.IdempotencyKeys.Remove(expiredKey);
                await db.SaveChangesAsync(ct);
            }

            // Pessimistic row-level lock on parent Resources row to serialize bookings per resource
            var connection = db.Database.GetDbConnection();
            if (connection.State != ConnectionState.Open)
            {
                await connection.OpenAsync(ct);
            }

            await using (var lockCmd = connection.CreateCommand())
            {
                lockCmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
                lockCmd.CommandText = GetResourceLockSql(db.Database.ProviderName);
                var parameter = lockCmd.CreateParameter();
                parameter.ParameterName = "@resourceId";
                parameter.Value = request.ResourceId;
                lockCmd.Parameters.Add(parameter);

                var lockedId = await lockCmd.ExecuteScalarAsync(ct);
                if (lockedId is null or DBNull)
                {
                    throw new NotFoundDomainException($"Resource with ID {request.ResourceId} was not found.");
                }
            }

            // Re-check idempotency key after acquiring resource row lock (handles concurrent identical retries)
            var postLockRecord = await db.IdempotencyKeys
                .AsNoTracking()
                .SingleOrDefaultAsync(k => k.UserId == userId && k.Key == idempotencyKey && k.ExpiresAtUtc > utcNow, ct);

            if (postLockRecord is not null)
            {
                if (!string.Equals(postLockRecord.RequestHash, requestHash, StringComparison.Ordinal))
                {
                    throw new UnprocessableDomainException(
                        "The provided Idempotency-Key was already used with a different request payload.");
                }

                await transaction.RollbackAsync(ct);
                return new BookingCommandResult(postLockRecord.ResponseStatusCode, postLockRecord.ResponseBody, WasReplayed: true);
            }

            var resource = await db.Resources
                .AsNoTracking()
                .Include(r => r.AvailabilityRules)
                .SingleOrDefaultAsync(r => r.Id == request.ResourceId, ct);

            if (resource is null || !resource.IsActive)
            {
                throw new NotFoundDomainException($"Resource with ID {request.ResourceId} was not found.");
            }

            var rulesForDay = resource.AvailabilityRules
                .Where(a => a.DayOfWeek == dayWindow.DayOfWeek)
                .ToList();

            if (!AvailabilityCalculator.IsIntervalCoveredByRules(
                    rulesForDay,
                    dayWindow.StartOffset,
                    dayWindow.EndOffset,
                    dayWindow.DurationMinutes))
            {
                throw new BadRequestDomainException(
                    "Requested time interval falls outside the resource's working hours or allowed duration rules.",
                    "invalid_time_range");
            }

            // Half-open interval [StartUtc, EndUtc) overlap check
            var hasOverlap = await db.Bookings.AnyAsync(b =>
                b.ResourceId == request.ResourceId &&
                b.Status == BookingStatus.Confirmed &&
                b.StartUtc < endUtc &&
                b.EndUtc > startUtc, ct);

            if (hasOverlap)
            {
                throw new ConflictDomainException("The requested time slot is already booked.", "slot_already_booked");
            }

            var totalPrice = Math.Round(
                (decimal)(endUtc - startUtc).TotalHours * resource.PricePerHour,
                2,
                MidpointRounding.AwayFromZero);

            var booking = new Booking
            {
                ResourceId = resource.Id,
                UserId = userId,
                StartUtc = startUtc,
                EndUtc = endUtc,
                TotalPrice = totalPrice,
                Status = BookingStatus.Confirmed,
                CreatedAtUtc = utcNow
            };

            db.Bookings.Add(booking);
            await db.SaveChangesAsync(ct);

            var responseDto = ToDto(booking, resource, utcNow);
            var responseJson = JsonSerializer.Serialize(responseDto, SerializerOptions);

            db.IdempotencyKeys.Add(new IdempotencyKey
            {
                UserId = userId,
                Key = idempotencyKey,
                RequestHash = requestHash,
                ResponseStatusCode = StatusCodes.Status201Created,
                ResponseBody = responseJson,
                CreatedAtUtc = utcNow,
                ExpiresAtUtc = utcNow.AddHours(24)
            });

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return new BookingCommandResult(StatusCodes.Status201Created, responseJson, WasReplayed: false);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();

            // Handle race where two simultaneous requests used the same Idempotency-Key on different resources
            var winningRecord = await db.IdempotencyKeys
                .AsNoTracking()
                .SingleOrDefaultAsync(k => k.UserId == userId && k.Key == idempotencyKey && k.ExpiresAtUtc > utcNow, ct);

            if (winningRecord is not null)
            {
                if (!string.Equals(winningRecord.RequestHash, requestHash, StringComparison.Ordinal))
                {
                    throw new UnprocessableDomainException(
                        "The provided Idempotency-Key was already used with a different request payload.");
                }

                return new BookingCommandResult(winningRecord.ResponseStatusCode, winningRecord.ResponseBody, WasReplayed: true);
            }

            throw;
        }
    }

    public async Task<IReadOnlyList<BookingResponse>> GetMyBookingsAsync(
        int userId,
        BookingStatus? status,
        CancellationToken ct)
    {
        var utcNow = UtcTimeHelper.UtcNowMicroseconds();

        IQueryable<Booking> query = db.Bookings
            .AsNoTracking()
            .Include(b => b.Resource)
            .Where(b => b.UserId == userId);

        if (status.HasValue)
        {
            query = query.Where(b => b.Status == status.Value);
        }

        var bookings = await query
            .OrderByDescending(b => b.StartUtc)
            .ToListAsync(ct);

        return bookings.Select(b => ToDto(b, b.Resource, utcNow)).ToList();
    }

    public async Task<PagedResponse<AdminBookingResponse>> GetAdminBookingsAsync(
        int? resourceId,
        int? userId,
        BookingStatus? status,
        string? fromRaw,
        string? toRaw,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        if (page < 1)
        {
            throw new BadRequestDomainException("page must be at least 1.", "invalid_pagination");
        }

        if (pageSize is < 1 or > 100)
        {
            throw new BadRequestDomainException("pageSize must be between 1 and 100.", "invalid_pagination");
        }

        DateTime? fromUtc = null;
        DateTime? toUtc = null;

        if (!string.IsNullOrWhiteSpace(fromRaw))
        {
            fromUtc = UtcTimeHelper.ParseStrictUtc(fromRaw, "from");
        }

        if (!string.IsNullOrWhiteSpace(toRaw))
        {
            toUtc = UtcTimeHelper.ParseStrictUtc(toRaw, "to");
        }

        if (fromUtc.HasValue && toUtc.HasValue && fromUtc.Value >= toUtc.Value)
        {
            throw new BadRequestDomainException("from must be strictly earlier than to.", "invalid_time_range");
        }

        var utcNow = UtcTimeHelper.UtcNowMicroseconds();

        IQueryable<Booking> query = db.Bookings
            .AsNoTracking()
            .Include(b => b.Resource)
            .Include(b => b.User);

        if (resourceId.HasValue)
        {
            query = query.Where(b => b.ResourceId == resourceId.Value);
        }

        if (userId.HasValue)
        {
            query = query.Where(b => b.UserId == userId.Value);
        }

        if (status.HasValue)
        {
            query = query.Where(b => b.Status == status.Value);
        }

        if (fromUtc.HasValue)
        {
            query = query.Where(b => b.EndUtc > fromUtc.Value);
        }

        if (toUtc.HasValue)
        {
            query = query.Where(b => b.StartUtc < toUtc.Value);
        }

        var totalCount = await query.CountAsync(ct);
        var totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)pageSize);

        var items = await query
            .OrderByDescending(b => b.StartUtc)
            .ThenByDescending(b => b.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        var mapped = items.Select(b =>
        {
            var startUtc = b.StartUtc.AsUtc();
            var endUtc = b.EndUtc.AsUtc();
            var deadlineUtc = startUtc.AddMinutes(-b.Resource.CancellationDeadlineMinutes);
            return new AdminBookingResponse(
                b.Id,
                b.ResourceId,
                b.Resource.Name,
                b.Resource.Type,
                b.UserId,
                b.User.Email,
                b.User.FullName,
                startUtc,
                endUtc,
                b.TotalPrice,
                b.Status,
                b.CreatedAtUtc.AsUtc(),
                b.CancelledAtUtc.AsUtc(),
                deadlineUtc,
                IsUpcoming: endUtc > utcNow && b.Status == BookingStatus.Confirmed);
        }).ToList();

        return new PagedResponse<AdminBookingResponse>(mapped, page, pageSize, totalCount, totalPages);
    }

    public async Task<BookingResponse> CancelBookingAsync(
        int bookingId,
        int currentUserId,
        bool isAdmin,
        CancellationToken ct)
    {
        var utcNow = UtcTimeHelper.UtcNowMicroseconds();

        var booking = await db.Bookings
            .Include(b => b.Resource)
            .SingleOrDefaultAsync(b => b.Id == bookingId, ct);

        if (booking is null)
        {
            throw new NotFoundDomainException($"Booking with ID {bookingId} was not found.");
        }

        if (booking.UserId != currentUserId && !isAdmin)
        {
            throw new ForbiddenDomainException("You are not allowed to cancel another user's booking.");
        }

        if (booking.Status == BookingStatus.Cancelled)
        {
            throw new ConflictDomainException("Booking is already cancelled.", "booking_already_cancelled");
        }

        var startUtc = booking.StartUtc.AsUtc();
        var deadlineUtc = startUtc.AddMinutes(-booking.Resource.CancellationDeadlineMinutes);
        if (utcNow > deadlineUtc)
        {
            throw new ConflictDomainException(
                $"Cancellation deadline passed. This booking had to be cancelled at least {booking.Resource.CancellationDeadlineMinutes} minutes before start ({deadlineUtc:O}).",
                "cancellation_deadline_passed");
        }

        booking.Status = BookingStatus.Cancelled;
        booking.CancelledAtUtc = utcNow;

        await db.SaveChangesAsync(ct);

        return ToDto(booking, booking.Resource, utcNow);
    }

    private static BookingResponse ToDto(Booking booking, Resource resource, DateTime utcNow)
    {
        var startUtc = booking.StartUtc.AsUtc();
        var endUtc = booking.EndUtc.AsUtc();
        var cancellationDeadlineUtc = startUtc.AddMinutes(-resource.CancellationDeadlineMinutes);

        return new BookingResponse(
            booking.Id,
            booking.ResourceId,
            resource.Name,
            resource.Type,
            booking.UserId,
            startUtc,
            endUtc,
            booking.TotalPrice,
            booking.Status,
            booking.CreatedAtUtc.AsUtc(),
            booking.CancelledAtUtc.AsUtc(),
            cancellationDeadlineUtc,
            IsUpcoming: endUtc > utcNow && booking.Status == BookingStatus.Confirmed);
    }

    private static string ComputeSha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }
}
