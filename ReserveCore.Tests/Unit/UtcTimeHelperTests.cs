using ReserveCore.Domain.Exceptions;
using ReserveCore.Infrastructure.Time;

namespace ReserveCore.Tests.Unit;

public sealed class UtcTimeHelperTests
{
    [Fact]
    public void ParseStrictUtc_WithZAndOffset_ConvertsToUtcMicroseconds()
    {
        var fromZ = UtcTimeHelper.ParseStrictUtc("2026-12-21T10:00:00.1234567Z", "startUtc");
        var fromOffset = UtcTimeHelper.ParseStrictUtc("2026-12-21T12:00:00+02:00", "startUtc");

        Assert.Equal(DateTimeKind.Utc, fromZ.Kind);
        Assert.Equal(new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc).AddMicroseconds(123456), fromZ);
        Assert.Equal(0, fromZ.Ticks % 10);

        Assert.Equal(DateTimeKind.Utc, fromOffset.Kind);
        Assert.Equal(new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc), fromOffset);
    }

    [Theory]
    [InlineData("2026-12-21T10:00:00")]
    [InlineData("2026-12-21")]
    [InlineData("")]
    [InlineData("not-a-timestamp")]
    public void ParseStrictUtc_WithoutExplicitTimezone_ThrowsBadRequest(string raw)
    {
        var ex = Assert.Throws<BadRequestDomainException>(() => UtcTimeHelper.ParseStrictUtc(raw, "startUtc"));
        Assert.Equal(400, ex.StatusCode);
    }

    [Theory]
    [InlineData("00:00", 0, 0, 0)]
    [InlineData("08:30", 8, 30, 0)]
    [InlineData("23:59:59", 23, 59, 59)]
    public void ParseTimeOfDay_ValidTimes_ParsesCorrectly(string raw, int hours, int minutes, int seconds)
    {
        var parsed = UtcTimeHelper.ParseTimeOfDay(raw, "openTimeUtc");
        Assert.Equal(new TimeSpan(hours, minutes, seconds), parsed);
    }

    [Fact]
    public void ParseAndFormatTimeOfDay_SupportsMidnight2400()
    {
        var parsed = UtcTimeHelper.ParseTimeOfDay("24:00", "closeTimeUtc");
        Assert.Equal(TimeSpan.FromHours(24), parsed);
        Assert.Equal("24:00", UtcTimeHelper.FormatTimeOfDay(parsed));
    }

    [Theory]
    [InlineData("25:00")]
    [InlineData("24:01")]
    [InlineData("-01:00")]
    [InlineData("8:00")]
    public void ParseTimeOfDay_InvalidTimes_ThrowsBadRequest(string raw)
    {
        Assert.Throws<BadRequestDomainException>(() => UtcTimeHelper.ParseTimeOfDay(raw, "openTimeUtc"));
    }

    [Fact]
    public void ValidateSingleUtcDayWindow_AllowsUpToMidnightNextDay()
    {
        var start = new DateTime(2026, 12, 21, 22, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);

        var window = UtcTimeHelper.ValidateSingleUtcDayWindow(start, end);

        Assert.Equal(new DateOnly(2026, 12, 21), window.Date);
        Assert.Equal(DayOfWeek.Monday, window.DayOfWeek);
        Assert.Equal(TimeSpan.FromHours(22), window.StartOffset);
        Assert.Equal(TimeSpan.FromHours(24), window.EndOffset);
        Assert.Equal(120, window.DurationMinutes);
    }

    [Fact]
    public void ValidateSingleUtcDayWindow_RejectsInvertedOrMultiDayRange()
    {
        var t1 = new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);
        Assert.Throws<BadRequestDomainException>(() => UtcTimeHelper.ValidateSingleUtcDayWindow(t1, t2));

        var late = new DateTime(2026, 12, 21, 22, 0, 0, DateTimeKind.Utc);
        var nextMorning = new DateTime(2026, 12, 22, 2, 0, 0, DateTimeKind.Utc);
        Assert.Throws<BadRequestDomainException>(() => UtcTimeHelper.ValidateSingleUtcDayWindow(late, nextMorning));
    }
}
