using System.Globalization;
using System.Text.RegularExpressions;

namespace RootedHearths.Api.Calendar;

public sealed record CalendarEventRequest(
    string? Title, string? Description, string? Location, bool IsAllDay,
    string? StartsAtUtc, string? EndsAtUtc, string? TimeZoneId,
    string? StartDate, string? EndDateExclusive, long? ExpectedRevision, string? Color = null, string? Visibility = null);

public sealed record CalendarRevisionRequest(long ExpectedRevision);

// Explicit series commands always supply an anchor and a complete rule.
// Ordinary event commands remain a separate, non-recurring API.
public sealed record CalendarRecurrenceInput(
    string? Frequency, int? Interval, int? Count = null, string? UntilDate = null);

public sealed record CalendarSeriesRequest(
    CalendarEventRequest? Anchor, CalendarRecurrenceInput? Recurrence);

public sealed record CalendarSeriesDto(
    CalendarEventDto Anchor, CalendarRecurrenceRule Recurrence);

// Render the occurrence's own span, but use Anchor.Id and Anchor.Revision
// only in the explicit series API. Key is an opaque display identity, not
// an editable event GUID. Ordinary events have no recurrence or source date.
public sealed record CalendarDisplayItemDto(
    string Key, CalendarEventDto Anchor, CalendarRecurrenceRule? Recurrence,
    DateOnly? OriginalStartDate, DateTimeOffset? StartsAtUtc, DateTimeOffset? EndsAtUtc,
    DateOnly? StartDate, DateOnly? EndDateExclusive);

public sealed record CalendarEventDto(
    Guid Id, Guid HouseholdId, string Title, string? Description, string? Location,
    bool IsAllDay, DateTimeOffset? StartsAtUtc, DateTimeOffset? EndsAtUtc,
    string? TimeZoneId, DateOnly? StartDate, DateOnly? EndDateExclusive,
    Guid CreatedByUserId, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc,
    long Revision, DateTimeOffset? DeletedAtUtc, string Color = CalendarEventColors.Default,
    string Visibility = CalendarEventVisibility.Shared);

public sealed record CalendarRange(
    DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc,
    DateOnly StartDate, DateOnly EndDateExclusive);

public static class CalendarValidation
{
    private static readonly Regex InstantPattern = new(
        @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?(?:Z|[+-][0-9]{2}:[0-9]{2})\z",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static bool TryInstant(string? value, out DateTimeOffset instant)
    {
        instant = default;
        if (value is null || value.Length > 40 || !InstantPattern.IsMatch(value)
            || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed))
            return false;

        // PostgreSQL stores microseconds; prevent a valid-looking range from
        // collapsing to identical instants when persisted.
        instant = NormalizeInstant(parsed);
        return instant != DateTimeOffset.MinValue;
    }

    internal static DateTimeOffset NormalizeInstant(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return utc.AddTicks(-(utc.Ticks % 10));
    }

    internal static bool TryDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out date)
        && date != DateOnly.MinValue && date != DateOnly.MaxValue;

    internal static TimeZoneInfo? FindTimeZone(string? zone) =>
        zone is { Length: > 0 and <= 128 }
        && (zone == "UTC" || TimeZoneInfo.TryConvertIanaIdToWindowsId(zone, out _))
        && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var timeZone)
            ? timeZone : null;

    public static CalendarRange? ParseRange(
        string? startsAtUtc, string? endsAtUtc, string? startDate, string? endDateExclusive)
    {
        if (!TryInstant(startsAtUtc, out var start)
            || !TryInstant(endsAtUtc, out var end)
            || end <= start || end - start > TimeSpan.FromDays(94)
            || !TryDate(startDate, out var firstDate)
            || !TryDate(endDateExclusive, out var lastDate)
            || lastDate.DayNumber - firstDate.DayNumber is < 1 or > 93)
            return null;

        return new(start, end, firstDate, lastDate);
    }

    public static bool TryApply(CalendarEvent item, CalendarEventRequest request)
    {
        var title = request.Title?.Trim();
        var description = request.Description?.Trim();
        var location = request.Location?.Trim();
        // Omitted/null colors preserve the existing value (or the new entity
        // default), so older clients cannot accidentally reset a color.
        var color = request.Color ?? item.Color;
        // Only the service authorizes changes in visibility. Validation keeps
        // omitted values intact and rejects unrecognized visibility keys.
        var visibility = request.Visibility ?? item.Visibility;
        if (!CalendarEventColors.IsAllowed(color) || !CalendarEventVisibility.IsAllowed(visibility))
            return false;
        if (string.IsNullOrWhiteSpace(title) || title.Length > 160
            || description is { Length: > 4000 } || location is { Length: > 300 }
            || title.Contains('\0') || description?.Contains('\0') == true
            || location?.Contains('\0') == true)
            return false;

        DateTimeOffset? startsAt = null, endsAt = null;
        DateOnly? startDate = null, endDate = null;
        string? zone = null;

        if (request.IsAllDay)
        {
            if (request.StartsAtUtc is not null || request.EndsAtUtc is not null
                || request.TimeZoneId is not null
                || !TryDate(request.StartDate, out var start)
                || !TryDate(request.EndDateExclusive, out var end)
                || end <= start)
                return false;
            startDate = start;
            endDate = end;
        }
        else
        {
            if (request.StartDate is not null || request.EndDateExclusive is not null
                || !TryInstant(request.StartsAtUtc, out var start)
                || !TryInstant(request.EndsAtUtc, out var end)
                || end <= start || FindTimeZone(request.TimeZoneId) is null)
                return false;
            startsAt = start;
            endsAt = end;
            zone = request.TimeZoneId;
        }

        item.Title = title;
        item.Description = string.IsNullOrEmpty(description) ? null : description;
        item.Location = string.IsNullOrEmpty(location) ? null : location;
        item.Color = color;
        item.Visibility = visibility;
        item.IsAllDay = request.IsAllDay;
        item.StartsAtUtc = startsAt;
        item.EndsAtUtc = endsAt;
        item.TimeZoneId = zone;
        item.StartDate = startDate;
        item.EndDateExclusive = endDate;
        return true;
    }
}
