using Microsoft.EntityFrameworkCore;
using ReserveCore.Data;
using ReserveCore.Domain.Entities;
using ReserveCore.Domain.Enums;
using ReserveCore.Domain.Exceptions;
using ReserveCore.DTOs;
using ReserveCore.Infrastructure.Time;

namespace ReserveCore.Services;

public sealed class ResourceService(AppDbContext db)
{
    public async Task<ResourceResponse> CreateAsync(CreateResourceRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 150)
        {
            throw new BadRequestDomainException("Resource name is required and must be at most 150 characters.");
        }

        if (string.IsNullOrWhiteSpace(request.Type) || request.Type.Trim().Length > 100)
        {
            throw new BadRequestDomainException("Resource type is required and must be at most 100 characters.");
        }

        if (request.Capacity < 1)
        {
            throw new BadRequestDomainException("Capacity must be at least 1.");
        }

        if (request.PricePerHour < 0)
        {
            throw new BadRequestDomainException("PricePerHour cannot be negative.");
        }

        var cancellationDeadline = request.CancellationDeadlineMinutes ?? 120;
        if (cancellationDeadline < 0)
        {
            throw new BadRequestDomainException("CancellationDeadlineMinutes cannot be negative.");
        }

        var rules = new List<AvailabilityRule>();
        if (request.AvailabilityRules is not null)
        {
            foreach (var ruleDto in request.AvailabilityRules)
            {
                if (!Enum.IsDefined(ruleDto.DayOfWeek))
                {
                    throw new BadRequestDomainException($"Invalid DayOfWeek value: {ruleDto.DayOfWeek}.");
                }

                var openTime = UtcTimeHelper.ParseTimeOfDay(ruleDto.OpenTimeUtc, "openTimeUtc");
                var closeTime = UtcTimeHelper.ParseTimeOfDay(ruleDto.CloseTimeUtc, "closeTimeUtc");

                if (openTime >= closeTime)
                {
                    throw new BadRequestDomainException(
                        $"openTimeUtc ({ruleDto.OpenTimeUtc}) must be strictly earlier than closeTimeUtc ({ruleDto.CloseTimeUtc}).",
                        "invalid_time_range");
                }

                if (ruleDto.MinDurationMinutes <= 0)
                {
                    throw new BadRequestDomainException("minDurationMinutes must be greater than 0.", "invalid_time_range");
                }

                if (ruleDto.MaxDurationMinutes < ruleDto.MinDurationMinutes)
                {
                    throw new BadRequestDomainException("maxDurationMinutes must be greater than or equal to minDurationMinutes.", "invalid_time_range");
                }

                if ((closeTime - openTime).TotalMinutes < ruleDto.MinDurationMinutes)
                {
                    throw new BadRequestDomainException(
                        "Operating window (closeTimeUtc - openTimeUtc) cannot be shorter than minDurationMinutes.",
                        "invalid_time_range");
                }

                rules.Add(new AvailabilityRule
                {
                    DayOfWeek = ruleDto.DayOfWeek,
                    OpenTimeUtc = openTime,
                    CloseTimeUtc = closeTime,
                    MinDurationMinutes = ruleDto.MinDurationMinutes,
                    MaxDurationMinutes = ruleDto.MaxDurationMinutes
                });
            }

            foreach (var dayGroup in rules.GroupBy(r => r.DayOfWeek))
            {
                var ordered = dayGroup.OrderBy(r => r.OpenTimeUtc).ToList();
                for (var i = 1; i < ordered.Count; i++)
                {
                    if (ordered[i].OpenTimeUtc < ordered[i - 1].CloseTimeUtc)
                    {
                        throw new BadRequestDomainException(
                            $"Overlapping availability rules detected for {dayGroup.Key}.",
                            "invalid_time_range");
                    }
                }
            }
        }

        var resource = new Resource
        {
            Name = request.Name.Trim(),
            Type = request.Type.Trim(),
            Capacity = request.Capacity,
            PricePerHour = Math.Round(request.PricePerHour, 2, MidpointRounding.AwayFromZero),
            CancellationDeadlineMinutes = cancellationDeadline,
            IsActive = true,
            RowVersion = 1,
            CreatedAtUtc = UtcTimeHelper.UtcNowMicroseconds(),
            AvailabilityRules = rules
        };

        db.Resources.Add(resource);
        await db.SaveChangesAsync(ct);

        return ToDto(resource);
    }

    public async Task<ResourceResponse> GetByIdAsync(int id, CancellationToken ct)
    {
        var resource = await db.Resources
            .AsNoTracking()
            .Include(r => r.AvailabilityRules)
            .SingleOrDefaultAsync(r => r.Id == id && r.IsActive, ct);

        if (resource is null)
        {
            throw new NotFoundDomainException($"Resource with ID {id} was not found.");
        }

        return ToDto(resource);
    }

    public async Task<IReadOnlyList<ResourceResponse>> GetAvailableAsync(
        string? fromRaw,
        string? toRaw,
        string? type,
        int? minCapacity,
        CancellationToken ct)
    {
        var hasFrom = !string.IsNullOrWhiteSpace(fromRaw);
        var hasTo = !string.IsNullOrWhiteSpace(toRaw);

        if (hasFrom != hasTo)
        {
            throw new BadRequestDomainException(
                "Both 'from' and 'to' query parameters must be provided together.",
                "invalid_time_range");
        }

        if (minCapacity.HasValue && minCapacity.Value < 1)
        {
            throw new BadRequestDomainException("minCapacity must be at least 1.");
        }

        IQueryable<Resource> query = db.Resources
            .AsNoTracking()
            .Include(r => r.AvailabilityRules)
            .Where(r => r.IsActive);

        if (!string.IsNullOrWhiteSpace(type))
        {
            var normalizedType = type.Trim();
            query = query.Where(r => r.Type == normalizedType);
        }

        if (minCapacity.HasValue)
        {
            query = query.Where(r => r.Capacity >= minCapacity.Value);
        }

        if (!hasFrom)
        {
            var allActive = await query.OrderBy(r => r.Id).ToListAsync(ct);
            return allActive.Select(ToDto).ToList();
        }

        var fromUtc = UtcTimeHelper.ParseStrictUtc(fromRaw, "from");
        var toUtc = UtcTimeHelper.ParseStrictUtc(toRaw, "to");
        var window = UtcTimeHelper.ValidateSingleUtcDayWindow(fromUtc, toUtc);

        var candidates = await query
            .Where(r => !r.Bookings.Any(b =>
                b.Status == BookingStatus.Confirmed &&
                b.StartUtc < toUtc &&
                b.EndUtc > fromUtc))
            .OrderBy(r => r.Id)
            .ToListAsync(ct);

        var available = candidates
            .Where(r => AvailabilityCalculator.IsIntervalCoveredByRules(
                r.AvailabilityRules.Where(a => a.DayOfWeek == window.DayOfWeek).ToList(),
                window.StartOffset,
                window.EndOffset,
                window.DurationMinutes))
            .Select(ToDto)
            .ToList();

        return available;
    }

    public async Task<ResourceSlotsResponse> GetDailySlotsAsync(
        int resourceId,
        string? dateRaw,
        int? slotDurationMinutes,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dateRaw) || !DateOnly.TryParseExact(dateRaw.Trim(), "yyyy-MM-dd", out var date))
        {
            throw new BadRequestDomainException("Query parameter 'date' is required in yyyy-MM-dd format.", "invalid_time_range");
        }

        var resource = await db.Resources
            .AsNoTracking()
            .Include(r => r.AvailabilityRules)
            .SingleOrDefaultAsync(r => r.Id == resourceId && r.IsActive, ct);

        if (resource is null)
        {
            throw new NotFoundDomainException($"Resource with ID {resourceId} was not found.");
        }

        var rulesForDay = resource.AvailabilityRules
            .Where(a => a.DayOfWeek == date.DayOfWeek)
            .OrderBy(a => a.OpenTimeUtc)
            .ToList();

        var dayStartUtc = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var dayEndUtc = dayStartUtc.AddDays(1);

        var confirmedBookings = await db.Bookings
            .AsNoTracking()
            .Where(b =>
                b.ResourceId == resourceId &&
                b.Status == BookingStatus.Confirmed &&
                b.StartUtc < dayEndUtc &&
                b.EndUtc > dayStartUtc)
            .OrderBy(b => b.StartUtc)
            .Select(b => new { b.StartUtc, b.EndUtc })
            .ToListAsync(ct);

        var bookingIntervals = confirmedBookings
            .Select(b => (b.StartUtc.AsUtc(), b.EndUtc.AsUtc()))
            .ToList();

        var (freeWindows, slots) = AvailabilityCalculator.CalculateDailyAvailability(
            rulesForDay,
            bookingIntervals,
            date,
            resource.PricePerHour,
            slotDurationMinutes);

        return new ResourceSlotsResponse(
            resource.Id,
            resource.Name,
            date,
            date.DayOfWeek,
            resource.PricePerHour,
            freeWindows,
            slots);
    }

    private static ResourceResponse ToDto(Resource resource) => new(
        resource.Id,
        resource.Name,
        resource.Type,
        resource.Capacity,
        resource.PricePerHour,
        resource.CancellationDeadlineMinutes,
        resource.IsActive,
        resource.RowVersion,
        resource.CreatedAtUtc.AsUtc(),
        resource.AvailabilityRules
            .OrderBy(a => a.DayOfWeek)
            .ThenBy(a => a.OpenTimeUtc)
            .Select(a => new AvailabilityRuleResponse(
                a.Id,
                a.DayOfWeek,
                UtcTimeHelper.FormatTimeOfDay(a.OpenTimeUtc),
                UtcTimeHelper.FormatTimeOfDay(a.CloseTimeUtc),
                a.MinDurationMinutes,
                a.MaxDurationMinutes))
            .ToList());
}
