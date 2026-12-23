using RootedHearths.Api.Households;

namespace RootedHearths.Api.Calendar;

public sealed class CalendarEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HouseholdId { get; set; }
    public Household Household { get; set; } = null!;

    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Location { get; set; }
    public string Color { get; set; } = CalendarEventColors.Default;
    public string Visibility { get; set; } = CalendarEventVisibility.Shared;

    // Timed events use UTC instants and the original time zone.
    // All-day events instead use dates, with an exclusive end.
    public bool IsAllDay { get; set; }
    public DateTimeOffset? StartsAtUtc { get; set; }
    public DateTimeOffset? EndsAtUtc { get; set; }
    public string? TimeZoneId { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDateExclusive { get; set; }

    // All four null denotes an ordinary, non-repeating event. A repeating
    // event is a series anchor; future occurrences are calculated on demand.
    public string? RecurrenceFrequency { get; set; }
    public int? RecurrenceInterval { get; set; }
    public int? RecurrenceCount { get; set; }
    public DateOnly? RecurrenceUntilDate { get; set; }

    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public long Revision { get; set; } = 1;

    public DateTimeOffset? DeletedAtUtc { get; set; }
    public Guid? DeletedByUserId { get; set; }
}
