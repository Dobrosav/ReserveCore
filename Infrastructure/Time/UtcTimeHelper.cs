using System.Globalization;
using System.Text.RegularExpressions;
using ReserveCore.Domain.Exceptions;

namespace ReserveCore.Infrastructure.Time;

public readonly record struct SingleDayWindow(
    DateOnly Date,
    DayOfWeek DayOfWeek,
    TimeSpan StartOffset,
    TimeSpan EndOffset,
    double DurationMinutes);

public static partial class UtcTimeHelper
{
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(?::\d{2}(?:\.\d{1,7})?)?(?:Z|z|[+-]\d{2}:?\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex Iso8601WithOffsetRegex();

    [GeneratedRegex(@"^(\d{2}):(\d{2})(?::(\d{2}))?$", RegexOptions.CultureInvariant)]
    private static partial Regex TimeOfDayRegex();

    public static DateTime UtcNowMicroseconds() => TruncateToMicroseconds(DateTime.UtcNow);

    public static DateTime TruncateToMicroseconds(DateTime utc)
    {
        var normalized = utc.Kind == DateTimeKind.Utc ? utc : utc.ToUniversalTime();
        return new DateTime(normalized.Ticks - (normalized.Ticks % 10), DateTimeKind.Utc);
    }

    public static DateTime AsUtc(this DateTime dt) => DateTime.SpecifyKind(dt, DateTimeKind.Utc);

    public static DateTime? AsUtc(this DateTime? dt) => dt.HasValue ? DateTime.SpecifyKind(dt.Value, DateTimeKind.Utc) : null;

    public static bool TryParseStrictUtc(string? raw, out DateTime utcDateTime)
    {
        utcDateTime = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (!Iso8601WithOffsetRegex().IsMatch(trimmed))
        {
            return false;
        }

        if (!DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
        {
            return false;
        }

        utcDateTime = TruncateToMicroseconds(dto.UtcDateTime);
        return true;
    }

    public static DateTime ParseStrictUtc(string? raw, string fieldName)
    {
        if (!TryParseStrictUtc(raw, out var utc))
        {
            throw new BadRequestDomainException(
                $"{fieldName} must be a valid ISO-8601 timestamp with explicit UTC 'Z' or timezone offset (e.g., 2026-12-21T10:00:00Z).",
                "invalid_time_range");
        }

        return utc;
    }

    public static TimeSpan ParseTimeOfDay(string? raw, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new BadRequestDomainException($"{fieldName} is required.", "invalid_time_range");
        }

        var trimmed = raw.Trim();
        var match = TimeOfDayRegex().Match(trimmed);
        if (!match.Success)
        {
            throw new BadRequestDomainException(
                $"{fieldName} must be in HH:mm or HH:mm:ss format between 00:00 and 24:00.",
                "invalid_time_range");
        }

        var hours = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var minutes = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var seconds = match.Groups[3].Success ? int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) : 0;

        if (hours == 24 && minutes == 0 && seconds == 0)
        {
            return TimeSpan.FromHours(24);
        }

        if (hours is < 0 or > 23 || minutes is < 0 or > 59 || seconds is < 0 or > 59)
        {
            throw new BadRequestDomainException(
                $"{fieldName} must be between 00:00 and 24:00.",
                "invalid_time_range");
        }

        return new TimeSpan(hours, minutes, seconds);
    }

    public static string FormatTimeOfDay(TimeSpan time)
    {
        if (time == TimeSpan.FromHours(24))
        {
            return "24:00";
        }

        return time.Seconds == 0
            ? $"{(int)time.TotalHours:D2}:{time.Minutes:D2}"
            : $"{(int)time.TotalHours:D2}:{time.Minutes:D2}:{time.Seconds:D2}";
    }

    public static SingleDayWindow ValidateSingleUtcDayWindow(DateTime startUtc, DateTime endUtc)
    {
        if (startUtc >= endUtc)
        {
            throw new BadRequestDomainException("startUtc must be strictly earlier than endUtc.", "invalid_time_range");
        }

        var sameDay = startUtc.Date == endUtc.Date;
        var endsAtMidnightNextDay = endUtc.Date == startUtc.Date.AddDays(1) && endUtc.TimeOfDay == TimeSpan.Zero;

        if (!sameDay && !endsAtMidnightNextDay)
        {
            throw new BadRequestDomainException(
                "Time interval must stay within a single UTC calendar day (up to 24:00 UTC).",
                "invalid_time_range");
        }

        var startOffset = startUtc - startUtc.Date;
        var endOffset = endUtc - startUtc.Date;
        var durationMinutes = (endUtc - startUtc).TotalMinutes;

        return new SingleDayWindow(
            DateOnly.FromDateTime(startUtc),
            startUtc.DayOfWeek,
            startOffset,
            endOffset,
            durationMinutes);
    }
}
