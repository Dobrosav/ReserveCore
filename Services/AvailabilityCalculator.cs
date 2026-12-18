using ReserveCore.Domain.Entities;
using ReserveCore.Domain.Exceptions;
using ReserveCore.DTOs;

namespace ReserveCore.Services;

public static class AvailabilityCalculator
{
    public static bool IsIntervalCoveredByRules(
        IReadOnlyList<AvailabilityRule> rulesForDay,
        TimeSpan startOffset,
        TimeSpan endOffset,
        double durationMinutes)
    {
        if (durationMinutes <= 0 || Math.Abs(durationMinutes - Math.Round(durationMinutes)) > 1e-6)
        {
            return false;
        }

        var exactMinutes = (int)Math.Round(durationMinutes);

        foreach (var rule in rulesForDay)
        {
            if (startOffset >= rule.OpenTimeUtc &&
                endOffset <= rule.CloseTimeUtc &&
                exactMinutes >= rule.MinDurationMinutes &&
                exactMinutes <= rule.MaxDurationMinutes)
            {
                return true;
            }
        }

        return false;
    }

    public static (IReadOnlyList<FreeWindowResponse> FreeWindows, IReadOnlyList<BookableSlotResponse> Slots) CalculateDailyAvailability(
        IReadOnlyList<AvailabilityRule> rulesForDay,
        IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> confirmedBookings,
        DateOnly date,
        decimal pricePerHour,
        int? requestedSlotDurationMinutes)
    {
        if (requestedSlotDurationMinutes.HasValue && requestedSlotDurationMinutes.Value <= 0)
        {
            throw new BadRequestDomainException("slotDurationMinutes must be a positive integer.", "invalid_time_range");
        }

        var dayStartUtc = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var freeWindows = new List<FreeWindowResponse>();
        var slots = new List<BookableSlotResponse>();

        foreach (var rule in rulesForDay.OrderBy(r => r.OpenTimeUtc))
        {
            var slotMinutes = requestedSlotDurationMinutes ?? rule.MinDurationMinutes;
            if (requestedSlotDurationMinutes.HasValue &&
                (slotMinutes < rule.MinDurationMinutes || slotMinutes > rule.MaxDurationMinutes))
            {
                throw new BadRequestDomainException(
                    $"Requested slotDurationMinutes ({slotMinutes}) must be between {rule.MinDurationMinutes} and {rule.MaxDurationMinutes} minutes for this rule.",
                    "invalid_time_range");
            }

            var ruleStartUtc = dayStartUtc.Add(rule.OpenTimeUtc);
            var ruleEndUtc = dayStartUtc.Add(rule.CloseTimeUtc);

            var currentWindows = new List<(DateTime StartUtc, DateTime EndUtc)> { (ruleStartUtc, ruleEndUtc) };

            foreach (var booking in confirmedBookings.OrderBy(b => b.StartUtc))
            {
                var nextWindows = new List<(DateTime StartUtc, DateTime EndUtc)>();
                foreach (var (winStart, winEnd) in currentWindows)
                {
                    if (booking.StartUtc >= winEnd || booking.EndUtc <= winStart)
                    {
                        nextWindows.Add((winStart, winEnd));
                        continue;
                    }

                    if (booking.StartUtc > winStart)
                    {
                        nextWindows.Add((winStart, booking.StartUtc));
                    }

                    if (booking.EndUtc < winEnd)
                    {
                        nextWindows.Add((booking.EndUtc, winEnd));
                    }
                }

                currentWindows = nextWindows;
                if (currentWindows.Count == 0)
                {
                    break;
                }
            }

            var slotStep = TimeSpan.FromMinutes(slotMinutes);
            var slotPrice = Math.Round((decimal)(slotMinutes / 60.0) * pricePerHour, 2, MidpointRounding.AwayFromZero);

            foreach (var (winStart, winEnd) in currentWindows)
            {
                var windowMinutes = (int)Math.Floor((winEnd - winStart).TotalMinutes);
                if (windowMinutes < rule.MinDurationMinutes)
                {
                    continue;
                }

                freeWindows.Add(new FreeWindowResponse(winStart, winEnd, windowMinutes));

                var cursor = winStart;
                while (cursor.Add(slotStep) <= winEnd)
                {
                    var slotEnd = cursor.Add(slotStep);
                    slots.Add(new BookableSlotResponse(cursor, slotEnd, slotMinutes, slotPrice));
                    cursor = slotEnd;
                }
            }
        }

        return (freeWindows, slots);
    }
}
