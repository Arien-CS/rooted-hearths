using System.Diagnostics.CodeAnalysis;

namespace RootedHearths.Api.Calendar;

/// <summary>A deliberately small supported recurrence subset, anchored on the
/// event's original civil date. Not an arbitrary external RRULE parser.</summary>
public sealed record CalendarRecurrenceRule(
    string Frequency, int Interval, int? Count, DateOnly? UntilDate)
{
    public const string Daily = "daily";
    public const string Weekly = "weekly";
    public const string Monthly = "monthly";
    public const string Yearly = "yearly";
    public const int FrequencyMaxLength = 16;
    public const int MaxInterval = 366;
    public const int MaxCount = 1000;
    public const int MaxDurationDays = 31;

    // PostgreSQL CHECK permits UNKNOWN; the explicit IS NOT NULL clauses
    // ensure partially populated rules cannot pass through three-valued logic.
    internal const string CheckConstraint =
        """
        (recurrence_frequency IS NULL AND recurrence_interval IS NULL
            AND recurrence_count IS NULL AND recurrence_until_date IS NULL)
        OR
        (recurrence_frequency IS NOT NULL
            AND recurrence_frequency IN ('daily', 'weekly', 'monthly', 'yearly')
            AND recurrence_interval IS NOT NULL AND recurrence_interval BETWEEN 1 AND 366
            AND (recurrence_count IS NULL OR recurrence_count BETWEEN 1 AND 1000)
            AND (recurrence_until_date IS NULL OR
                (recurrence_count IS NULL AND recurrence_until_date > DATE '0001-01-01'
                    AND recurrence_until_date < DATE '9999-12-31')))
        """;

    internal const string DurationCheckConstraint =
        """
        recurrence_frequency IS NULL
        OR (is_all_day AND end_date_exclusive - start_date BETWEEN 1 AND 31)
        OR (NOT is_all_day AND ends_at_utc - starts_at_utc > INTERVAL '0 seconds'
            AND ends_at_utc - starts_at_utc <= INTERVAL '31 days')
        """;

    public static bool TryRead(CalendarEvent item,
        [NotNullWhen(true)] out CalendarRecurrenceRule? rule)
    {
        rule = null;
        var frequency = item.RecurrenceFrequency;
        if (frequency is not (Daily or Weekly or Monthly or Yearly)
            || item.RecurrenceInterval is not int interval || interval is < 1 or > MaxInterval
            || item.RecurrenceCount is < 1 or > MaxCount
            || (item.RecurrenceCount is not null && item.RecurrenceUntilDate is not null)
            || item.RecurrenceUntilDate == DateOnly.MinValue
            || item.RecurrenceUntilDate == DateOnly.MaxValue)
            return false;

        rule = new(frequency, interval, item.RecurrenceCount, item.RecurrenceUntilDate);
        return true;
    }
}
