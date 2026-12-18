using ReserveCore.Domain.Entities;
using ReserveCore.Domain.Exceptions;
using ReserveCore.Services;

namespace ReserveCore.Tests.Unit;

public sealed class AvailabilityCalculatorTests
{
    [Fact]
    public void CalculateDailyAvailability_SubtractsBookingsAndDropsTooShortFragments()
    {
        var date = new DateOnly(2026, 12, 21); // Monday
        var rules = new List<AvailabilityRule>
        {
            new()
            {
                DayOfWeek = DayOfWeek.Monday,
                OpenTimeUtc = TimeSpan.FromHours(8),
                CloseTimeUtc = TimeSpan.FromHours(13),
                MinDurationMinutes = 60,
                MaxDurationMinutes = 180
            }
        };

        // Booking 08:30-09:30 leaves 08:00-08:30 (30 min < MinDuration 60 -> dropped!)
        // Booking 10:30-11:30 leaves 09:30-10:30 (60 min -> kept) and 11:30-13:00 (90 min -> kept, 1 slot of 60m)
        var bookings = new List<(DateTime StartUtc, DateTime EndUtc)>
        {
            (new DateTime(2026, 12, 21, 8, 30, 0, DateTimeKind.Utc), new DateTime(2026, 12, 21, 9, 30, 0, DateTimeKind.Utc)),
            (new DateTime(2026, 12, 21, 10, 30, 0, DateTimeKind.Utc), new DateTime(2026, 12, 21, 11, 30, 0, DateTimeKind.Utc))
        };

        var (freeWindows, slots) = AvailabilityCalculator.CalculateDailyAvailability(
            rules, bookings, date, pricePerHour: 30.00m, requestedSlotDurationMinutes: null);

        Assert.Equal(2, freeWindows.Count);
        Assert.Equal(new DateTime(2026, 12, 21, 9, 30, 0, DateTimeKind.Utc), freeWindows[0].StartUtc);
        Assert.Equal(new DateTime(2026, 12, 21, 10, 30, 0, DateTimeKind.Utc), freeWindows[0].EndUtc);
        Assert.Equal(60, freeWindows[0].DurationMinutes);

        Assert.Equal(new DateTime(2026, 12, 21, 11, 30, 0, DateTimeKind.Utc), freeWindows[1].StartUtc);
        Assert.Equal(new DateTime(2026, 12, 21, 13, 0, 0, DateTimeKind.Utc), freeWindows[1].EndUtc);
        Assert.Equal(90, freeWindows[1].DurationMinutes);

        Assert.Equal(2, slots.Count);
        Assert.All(slots, s => Assert.Equal(30.00m, s.Price));
    }

    [Fact]
    public void CalculateDailyAvailability_HandlesAdjacentHalfOpenBookingsCleanly()
    {
        var date = new DateOnly(2026, 12, 21);
        var rules = new List<AvailabilityRule>
        {
            new()
            {
                DayOfWeek = DayOfWeek.Monday,
                OpenTimeUtc = TimeSpan.FromHours(8),
                CloseTimeUtc = TimeSpan.FromHours(12),
                MinDurationMinutes = 60,
                MaxDurationMinutes = 120
            }
        };

        var bookings = new List<(DateTime StartUtc, DateTime EndUtc)>
        {
            (new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc)),
            (new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 21, 11, 0, 0, DateTimeKind.Utc))
        };

        var (freeWindows, slots) = AvailabilityCalculator.CalculateDailyAvailability(
            rules, bookings, date, pricePerHour: 20.00m, requestedSlotDurationMinutes: 60);

        Assert.Equal(2, freeWindows.Count);
        Assert.Equal((new DateTime(2026, 12, 21, 8, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc)),
            (freeWindows[0].StartUtc, freeWindows[0].EndUtc));
        Assert.Equal((new DateTime(2026, 12, 21, 11, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc)),
            (freeWindows[1].StartUtc, freeWindows[1].EndUtc));
        Assert.Equal(2, slots.Count);
    }

    [Fact]
    public void CalculateDailyAvailability_OutOfBoundsRequestedDuration_ThrowsBadRequest()
    {
        var rules = new List<AvailabilityRule>
        {
            new()
            {
                DayOfWeek = DayOfWeek.Monday,
                OpenTimeUtc = TimeSpan.FromHours(8),
                CloseTimeUtc = TimeSpan.FromHours(18),
                MinDurationMinutes = 60,
                MaxDurationMinutes = 120
            }
        };

        Assert.Throws<BadRequestDomainException>(() =>
            AvailabilityCalculator.CalculateDailyAvailability(
                rules, [], new DateOnly(2026, 12, 21), 25m, requestedSlotDurationMinutes: 180));
    }

    [Fact]
    public void IsIntervalCoveredByRules_ValidatesHoursDurationAndNonWorkingDays()
    {
        var rules = new List<AvailabilityRule>
        {
            new()
            {
                DayOfWeek = DayOfWeek.Monday,
                OpenTimeUtc = TimeSpan.FromHours(8),
                CloseTimeUtc = TimeSpan.FromHours(18),
                MinDurationMinutes = 60,
                MaxDurationMinutes = 120
            }
        };

        Assert.True(AvailabilityCalculator.IsIntervalCoveredByRules(rules, TimeSpan.FromHours(10), TimeSpan.FromHours(11), 60));
        Assert.False(AvailabilityCalculator.IsIntervalCoveredByRules(rules, TimeSpan.FromHours(7), TimeSpan.FromHours(8), 60));
        Assert.False(AvailabilityCalculator.IsIntervalCoveredByRules(rules, TimeSpan.FromHours(10), TimeSpan.FromHours(10.5), 30));
        Assert.False(AvailabilityCalculator.IsIntervalCoveredByRules(rules, TimeSpan.FromHours(10), TimeSpan.FromHours(13), 180));
        Assert.False(AvailabilityCalculator.IsIntervalCoveredByRules([], TimeSpan.FromHours(10), TimeSpan.FromHours(11), 60));
    }
}
