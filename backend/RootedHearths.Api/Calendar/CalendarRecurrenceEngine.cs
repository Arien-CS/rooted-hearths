namespace RootedHearths.Api.Calendar;

public enum RecurrenceExpansionStatus { Success, InvalidInput, LimitExceeded }

// A series occurrence is identified by its parent event and its original
// local start date, not by a generated database row or device-local date.
public sealed record CalendarOccurrence(
    Guid SeriesId, DateOnly OriginalStartDate,
    DateTimeOffset? StartsAtUtc, DateTimeOffset? EndsAtUtc,
    DateOnly? StartDate, DateOnly? EndDateExclusive);

public sealed record RecurrenceExpansion(
    RecurrenceExpansionStatus Status, IReadOnlyList<CalendarOccurrence> Occurrences, int CandidateChecks = 0);

/// <summary>Pure, bounded date calculation. Call only after the caller has
/// authorized access to the series anchor; this is not an authorization API.</summary>
public static class CalendarRecurrenceEngine
{
    public const int MaxOccurrences = 500;
    public const int MaxCandidateChecks = 20_000;

    private sealed record Schedule(
        DateOnly Anchor, TimeZoneInfo? Zone, TimeOnly StartTime,
        TimeSpan Duration, int AllDaySpan);

    private static RecurrenceExpansion Failure(RecurrenceExpansionStatus status, int candidateChecks = 0) =>
        new(status, Array.Empty<CalendarOccurrence>(), candidateChecks);

    // Separate validation lets the future API reject bad rules before saving.
    public static bool IsValid(CalendarEvent item) =>
        CalendarRecurrenceRule.TryRead(item, out var rule)
        && BuildSchedule(item, rule) is not null;

    public static RecurrenceExpansion Expand(
        CalendarEvent item, CalendarRange range, int limit = MaxOccurrences,
        int candidateLimit = MaxCandidateChecks, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (limit is < 1 or > MaxOccurrences || candidateLimit is < 1 or > MaxCandidateChecks
            || !CalendarRecurrenceRule.TryRead(item, out var rule)
            || BuildSchedule(item, rule) is not { } schedule
            || range.StartsAtUtc >= range.EndsAtUtc
            || range.EndsAtUtc - range.StartsAtUtc > TimeSpan.FromDays(94)
            || !SupportedDate(range.StartDate) || !SupportedDate(range.EndDateExclusive)
            || range.EndDateExclusive.DayNumber - range.StartDate.DayNumber is < 1 or > 93)
            return Failure(RecurrenceExpansionStatus.InvalidInput);

        // The earliest possible overlapping start precedes the window by at
        // most one occurrence's duration. A one-day UTC/civil-date cushion
        // covers every supported UTC offset, including DST transitions.
        var earliestDay = item.IsAllDay
            ? range.StartDate.DayNumber - schedule.AllDaySpan + 1
            : DateOnly.FromDateTime(range.StartsAtUtc.UtcDateTime).DayNumber
                - (int)Math.Ceiling(schedule.Duration.TotalDays) - 1;
        var latestDay = item.IsAllDay
            ? range.EndDateExclusive.DayNumber - 1
            : DateOnly.FromDateTime(range.EndsAtUtc.UtcDateTime).DayNumber + 1;
        earliestDay = Math.Max(schedule.Anchor.DayNumber, earliestDay);
        latestDay = Math.Min(DateOnly.MaxValue.DayNumber - 1, latestDay);
        if (rule.UntilDate is { } until)
            latestDay = Math.Min(latestDay, until.DayNumber);

        var occurrences = new List<CalendarOccurrence>();
        if (earliestDay > latestDay)
            return new(RecurrenceExpansionStatus.Success, occurrences);

        var latest = DateOnly.FromDayNumber(latestDay);
        // COUNT is global from the anchor and counts only real occurrences,
        // so finite-count rules must count from the beginning. Other rules
        // can jump arithmetically near the requested date window.
        long slot = rule.Count is not null
            ? 0 : FirstPotentialSlot(schedule.Anchor, DateOnly.FromDayNumber(earliestDay), rule);
        var emitted = 0;
        var checkedCandidates = 0;

        while (TryCandidateDate(schedule.Anchor, rule, slot, latest, out var candidate))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (checkedCandidates == candidateLimit)
                return Failure(RecurrenceExpansionStatus.LimitExceeded, checkedCandidates);
            checkedCandidates++;
            slot++;
            if (candidate is not { } date)
                continue; // e.g. a monthly series on the 31st in February

            var occurrence = BuildOccurrence(item, schedule, date);
            if (occurrence is null)
                continue; // nonexistent local wall time, or unrepresentable end
            emitted++;

            var overlaps = item.IsAllDay
                ? occurrence.StartDate < range.EndDateExclusive
                    && occurrence.EndDateExclusive > range.StartDate
                : occurrence.StartsAtUtc < range.EndsAtUtc
                    && occurrence.EndsAtUtc > range.StartsAtUtc;
            if (overlaps)
            {
                if (occurrences.Count == limit)
                    return Failure(RecurrenceExpansionStatus.LimitExceeded, checkedCandidates);
                occurrences.Add(occurrence);
            }

            if (rule.Count is { } count && emitted >= count)
                break;
        }

        return new(RecurrenceExpansionStatus.Success, occurrences, checkedCandidates);
    }

    private static bool SupportedDate(DateOnly date) =>
        date != DateOnly.MinValue && date != DateOnly.MaxValue;

    private static Schedule? BuildSchedule(CalendarEvent item, CalendarRecurrenceRule rule)
    {
        Schedule schedule;
        if (item.IsAllDay)
        {
            if (item.StartDate is not { } first || item.EndDateExclusive is not { } end
                || !SupportedDate(first) || !SupportedDate(end)
                || item.StartsAtUtc is not null || item.EndsAtUtc is not null || item.TimeZoneId is not null)
                return null;

            var span = end.DayNumber - first.DayNumber;
            if (span is < 1 or > CalendarRecurrenceRule.MaxDurationDays)
                return null;
            schedule = new(first, null, default, default, span);
        }
        else
        {
            if (item.StartsAtUtc is not { } start || item.EndsAtUtc is not { } end
                || start == DateTimeOffset.MinValue || start >= end
                || item.StartDate is not null || item.EndDateExclusive is not null
                || CalendarValidation.FindTimeZone(item.TimeZoneId) is not { } zone)
                return null;

            var duration = end - start;
            if (duration > TimeSpan.FromDays(CalendarRecurrenceRule.MaxDurationDays))
                return null;

            var wall = TimeZoneInfo.ConvertTime(start, zone).DateTime;
            var anchor = DateOnly.FromDateTime(wall);
            if (!SupportedDate(anchor))
                return null;
            schedule = new(anchor, zone, TimeOnly.FromDateTime(wall), duration, 0);
        }

        return rule.UntilDate is { } until && until < schedule.Anchor ? null : schedule;
    }

    private static long MonthIndex(DateOnly date) => (date.Year - 1) * 12L + date.Month - 1;

    private static long FirstPotentialSlot(DateOnly anchor, DateOnly earliest, CalendarRecurrenceRule rule) =>
        rule.Frequency switch
        {
            CalendarRecurrenceRule.Daily => (earliest.DayNumber - anchor.DayNumber) / rule.Interval,
            CalendarRecurrenceRule.Weekly => (earliest.DayNumber - anchor.DayNumber) / (7L * rule.Interval),
            CalendarRecurrenceRule.Monthly => (MonthIndex(earliest) - MonthIndex(anchor)) / rule.Interval,
            CalendarRecurrenceRule.Yearly => (earliest.Year - anchor.Year) / rule.Interval,
            _ => throw new InvalidOperationException("Unvalidated recurrence rule.")
        };

    // False means no further candidates can lie within the requested range;
    // true/null means this particular calendar date does not exist.
    private static bool TryCandidateDate(DateOnly anchor, CalendarRecurrenceRule rule,
        long slot, DateOnly latest, out DateOnly? candidate)
    {
        candidate = null;
        if (rule.Frequency is CalendarRecurrenceRule.Daily or CalendarRecurrenceRule.Weekly)
        {
            var step = rule.Interval * (rule.Frequency == CalendarRecurrenceRule.Weekly ? 7L : 1L);
            var day = anchor.DayNumber + slot * step;
            if (day > latest.DayNumber)
                return false;
            candidate = DateOnly.FromDayNumber((int)day);
            return true;
        }

        int year, month;
        if (rule.Frequency == CalendarRecurrenceRule.Monthly)
        {
            var target = MonthIndex(anchor) + slot * rule.Interval;
            if (target > MonthIndex(latest))
                return false;
            year = (int)(target / 12) + 1;
            month = (int)(target % 12) + 1;
        }
        else
        {
            var target = anchor.Year + slot * rule.Interval;
            if (target > latest.Year)
                return false;
            year = (int)target;
            month = anchor.Month;
        }

        if (anchor.Day > DateTime.DaysInMonth(year, month))
            return true;
        var date = new DateOnly(year, month, anchor.Day);
        if (date > latest)
            return false;
        candidate = date;
        return true;
    }

    private static CalendarOccurrence? BuildOccurrence(CalendarEvent item, Schedule schedule, DateOnly date)
    {
        if (item.IsAllDay)
        {
            var endDay = date.DayNumber + schedule.AllDaySpan;
            if (endDay >= DateOnly.MaxValue.DayNumber)
                return null;
            return new(item.Id, date, null, null, date, DateOnly.FromDayNumber(endDay));
        }

        // Keep the exact anchor instant, even if the original local clock
        // time was ambiguous. Later repeated wall times choose the earlier
        // instant; nonexistent wall times are skipped and do not count.
        if (date == schedule.Anchor)
            return new(item.Id, date, item.StartsAtUtc!.Value.ToUniversalTime(),
                item.EndsAtUtc!.Value.ToUniversalTime(), null, null);

        var zone = schedule.Zone!;
        var wall = date.ToDateTime(schedule.StartTime, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wall))
            return null;
        var offset = zone.IsAmbiguousTime(wall)
            ? zone.GetAmbiguousTimeOffsets(wall).Max()
            : zone.GetUtcOffset(wall);
        try
        {
            var start = new DateTimeOffset(wall, offset).ToUniversalTime();
            if (start == DateTimeOffset.MinValue)
                return null;
            return new(item.Id, date, start, start.Add(schedule.Duration), null, null);
        }
        catch (ArgumentException)
        {
            // Conversion or end arithmetic can exceed the representable
            // timestamp range near the database/API's calendar bounds.
            return null;
        }
    }
}
