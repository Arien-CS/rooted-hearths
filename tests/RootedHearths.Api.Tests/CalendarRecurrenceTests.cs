using System.Globalization;
using RootedHearths.Api.Calendar;
using Xunit;

namespace RootedHearths.Api.Tests;

public class CalendarRecurrenceTests
{
    private static DateOnly Date(string value) =>
        DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTimeOffset Instant(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    private static CalendarRange Window(string first, string exclusiveEnd) => new(
        Instant(first + "T00:00:00Z"), Instant(exclusiveEnd + "T00:00:00Z"),
        Date(first), Date(exclusiveEnd));

    private static CalendarEvent AllDay(string start, string end, string frequency,
        int interval = 1, int? count = null, string? until = null) => new()
    {
        IsAllDay = true, StartDate = Date(start), EndDateExclusive = Date(end),
        RecurrenceFrequency = frequency, RecurrenceInterval = interval,
        RecurrenceCount = count, RecurrenceUntilDate = until is null ? null : Date(until)
    };

    private static CalendarEvent Timed(string start, string end, string frequency,
        int interval = 1, int? count = null, string? until = null) => new()
    {
        StartsAtUtc = Instant(start), EndsAtUtc = Instant(end), TimeZoneId = "America/Chicago",
        RecurrenceFrequency = frequency, RecurrenceInterval = interval,
        RecurrenceCount = count, RecurrenceUntilDate = until is null ? null : Date(until)
    };

    private static IReadOnlyList<CalendarOccurrence> Expand(CalendarEvent item,
        string first, string exclusiveEnd)
    {
        Assert.True(CalendarRecurrenceEngine.IsValid(item));
        var result = CalendarRecurrenceEngine.Expand(item, Window(first, exclusiveEnd));
        Assert.Equal(RecurrenceExpansionStatus.Success, result.Status);
        Assert.All(result.Occurrences, occurrence => Assert.Equal(item.Id, occurrence.SeriesId));
        return result.Occurrences;
    }

    private static void AssertDates(IReadOnlyList<CalendarOccurrence> occurrences,
        params string[] expected) =>
        Assert.Equal(expected.Select(Date).ToArray(), occurrences.Select(e => e.OriginalStartDate).ToArray());

    [Fact]
    public void DailyIntervalAndGlobalCountIncludeAnchorAcrossSeparateWindows()
    {
        var item = AllDay("2027-01-01", "2027-01-02", "daily", 2, 3);
        AssertDates(Expand(item, "2027-01-01", "2027-01-08"), "2027-01-01", "2027-01-03", "2027-01-05");
        AssertDates(Expand(item, "2027-01-03", "2027-01-08"), "2027-01-03", "2027-01-05");
        Assert.Empty(Expand(item, "2027-01-06", "2027-02-01"));
    }

    [Fact]
    public void WeeklyIntervalCrossesYearAndUntilDateIsInclusive()
    {
        var item = AllDay("2026-12-27", "2026-12-28", "weekly", 2, until: "2027-01-24");
        AssertDates(Expand(item, "2026-12-01", "2027-02-01"), "2026-12-27", "2027-01-10", "2027-01-24");
        AssertDates(Expand(item, "2027-01-24", "2027-01-25"), "2027-01-24");
        Assert.Empty(Expand(item, "2027-01-25", "2027-02-15"));
    }

    [Fact]
    public void MonthlyRuleSkipsMissingDatesWithoutClampingOrConsumingCount()
    {
        var item = AllDay("2027-01-31", "2027-02-01", "monthly", count: 3);
        AssertDates(Expand(item, "2027-01-01", "2027-04-01"), "2027-01-31", "2027-03-31");
        AssertDates(Expand(item, "2027-05-01", "2027-06-01"), "2027-05-31");
        Assert.Empty(Expand(item, "2027-07-01", "2027-08-01"));
    }

    [Fact]
    public void MonthlyIntervalStaysAnchoredToOriginalMonthAndDay()
    {
        var item = AllDay("2027-01-31", "2027-02-01", "monthly", 2);
        AssertDates(Expand(item, "2027-01-01", "2027-04-01"), "2027-01-31", "2027-03-31");
        AssertDates(Expand(item, "2027-07-01", "2027-10-01"), "2027-07-31");
    }

    [Fact]
    public void YearlyLeapDayConsumesOnlyRealOccurrences()
    {
        var item = AllDay("2024-02-29", "2024-03-01", "yearly", count: 3);
        AssertDates(Expand(item, "2024-02-01", "2024-03-01"), "2024-02-29");
        Assert.Empty(Expand(item, "2025-02-01", "2025-03-01"));
        AssertDates(Expand(item, "2028-02-01", "2028-03-01"), "2028-02-29");
        AssertDates(Expand(item, "2032-02-01", "2032-03-01"), "2032-02-29");
        Assert.Empty(Expand(item, "2036-02-01", "2036-03-01"));
    }

    [Fact]
    public void MultiDayAllDayOccurrencesUseExclusiveEndAndOverlapTheWindow()
    {
        var item = AllDay("2027-01-01", "2027-01-04", "weekly");
        var overlap = Assert.Single(Expand(item, "2027-01-03", "2027-01-04"));
        Assert.Equal(Date("2027-01-01"), overlap.StartDate);
        Assert.Equal(Date("2027-01-04"), overlap.EndDateExclusive);
        Assert.Null(overlap.StartsAtUtc);
        Assert.Null(overlap.EndsAtUtc);
        Assert.Empty(Expand(item, "2027-01-04", "2027-01-08"));
        var later = Assert.Single(Expand(item, "2027-01-08", "2027-01-09"));
        Assert.Equal(Date("2027-01-11"), later.EndDateExclusive);
    }

    [Fact]
    public void TimedWeeklyEventsFollowOriginalZoneAcrossSpringForward()
    {
        // 9:00 in Chicago is 15:00 UTC in winter and 14:00 UTC in summer.
        var item = Timed("2027-03-07T15:00:37.123456Z", "2027-03-07T16:00:37.123456Z",
            "weekly", count: 2);
        var occurrences = Expand(item, "2027-03-01", "2027-04-01");
        AssertDates(occurrences, "2027-03-07", "2027-03-14");
        Assert.Equal(item.StartsAtUtc, occurrences[0].StartsAtUtc);
        Assert.Equal(item.EndsAtUtc, occurrences[0].EndsAtUtc);
        Assert.Equal(Instant("2027-03-14T14:00:37.123456Z"), occurrences[1].StartsAtUtc);
        Assert.Equal(Instant("2027-03-14T15:00:37.123456Z"), occurrences[1].EndsAtUtc);
        Assert.All(occurrences, occurrence =>
        {
            Assert.Null(occurrence.StartDate);
            Assert.Null(occurrence.EndDateExclusive);
        });
    }

    [Fact]
    public void SpringGapIsSkippedWithoutConsumingCount()
    {
        var item = Timed("2027-03-07T08:30:00Z", "2027-03-07T09:30:00Z", "weekly", count: 3);
        var occurrences = Expand(item, "2027-03-01", "2027-04-01");
        AssertDates(occurrences, "2027-03-07", "2027-03-21", "2027-03-28");
        Assert.Equal(Instant("2027-03-21T07:30:00Z"), occurrences[1].StartsAtUtc);
        Assert.Empty(Expand(item, "2027-04-01", "2027-05-01"));
    }

    [Fact]
    public void AutumnRepeatedTimeUsesEarlierInstantAndExactAnchorIsPreserved()
    {
        var item = Timed("2027-10-31T06:30:00Z", "2027-10-31T07:30:00Z", "weekly", count: 3);
        var occurrences = Expand(item, "2027-10-30", "2027-11-16");
        AssertDates(occurrences, "2027-10-31", "2027-11-07", "2027-11-14");
        Assert.Equal(Instant("2027-11-07T06:30:00Z"), occurrences[1].StartsAtUtc);
        Assert.Equal(Instant("2027-11-07T07:30:00Z"), occurrences[1].EndsAtUtc);
        Assert.Equal(Instant("2027-11-14T07:30:00Z"), occurrences[2].StartsAtUtc);

        var exactAnchor = Timed("2027-11-07T07:30:00Z", "2027-11-07T08:30:00Z", "weekly", count: 2);
        var exactOccurrences = Expand(exactAnchor, "2027-11-01", "2027-11-16");
        Assert.Equal(exactAnchor.StartsAtUtc, exactOccurrences[0].StartsAtUtc);
        Assert.Equal(exactAnchor.EndsAtUtc, exactOccurrences[0].EndsAtUtc);
    }

    [Fact]
    public void TimedOverlapUsesUtcWindowAndStableOriginalLocalDate()
    {
        // The intended Chicago date is January 1; the UTC start is January 2.
        var item = Timed("2027-01-02T05:30:00Z", "2027-01-02T07:30:00Z", "daily");
        var range = new CalendarRange(Instant("2027-01-03T06:00:00Z"),
            Instant("2027-01-03T07:00:00Z"), Date("2027-01-03"), Date("2027-01-04"));
        var result = CalendarRecurrenceEngine.Expand(item, range);
        Assert.Equal(RecurrenceExpansionStatus.Success, result.Status);
        var occurrence = Assert.Single(result.Occurrences);
        Assert.Equal(Date("2027-01-02"), occurrence.OriginalStartDate);
        Assert.Equal(Instant("2027-01-03T05:30:00Z"), occurrence.StartsAtUtc);
        Assert.Equal(Instant("2027-01-03T07:30:00Z"), occurrence.EndsAtUtc);

        var boundary = range with { StartsAtUtc = Instant("2027-01-03T07:30:00Z"),
            EndsAtUtc = Instant("2027-01-04T05:30:00Z") };
        Assert.Empty(CalendarRecurrenceEngine.Expand(item, boundary).Occurrences);
    }

    [Fact]
    public void TimedUntilAppliesToOriginalLocalDateNotUtcDate()
    {
        var item = Timed("2027-01-02T05:30:00Z", "2027-01-02T06:30:00Z", "daily", until: "2027-01-02");
        AssertDates(Expand(item, "2027-01-03", "2027-01-04"), "2027-01-02");
        Assert.Empty(Expand(item, "2027-01-04", "2027-01-05"));
    }

    [Fact]
    public void IndefiniteOldAnchorJumpsToWindowWithoutEnumeratingCenturies()
    {
        var item = AllDay("1900-01-01", "1900-01-02", "daily");
        AssertDates(Expand(item, "2027-01-01", "2027-01-04"), "2027-01-01", "2027-01-02", "2027-01-03");
    }

    [Fact]
    public void ExpansionLimitsNeverReturnPartialResults()
    {
        var item = AllDay("2027-01-01", "2027-01-02", "daily");
        var range = Window("2027-01-01", "2027-01-05");
        var exact = CalendarRecurrenceEngine.Expand(item, range, 4);
        Assert.Equal(RecurrenceExpansionStatus.Success, exact.Status);
        AssertDates(exact.Occurrences, "2027-01-01", "2027-01-02", "2027-01-03", "2027-01-04");
        var result = CalendarRecurrenceEngine.Expand(item, range, 3);
        Assert.Equal(RecurrenceExpansionStatus.LimitExceeded, result.Status);
        Assert.Empty(result.Occurrences);
        Assert.Equal(RecurrenceExpansionStatus.InvalidInput,
            CalendarRecurrenceEngine.Expand(item, range, 0).Status);
        Assert.Equal(RecurrenceExpansionStatus.InvalidInput,
            CalendarRecurrenceEngine.Expand(item, Window("2027-01-01", "2027-06-01")).Status);
    }

    [Theory]
    [InlineData(null, 1, null, null)]
    [InlineData("daily", null, null, null)]
    [InlineData("DAILY", 1, null, null)]
    [InlineData("hourly", 1, null, null)]
    [InlineData("daily", 0, null, null)]
    [InlineData("weekly", 367, null, null)]
    [InlineData("monthly", 1, 0, null)]
    [InlineData("yearly", 1, 1001, null)]
    [InlineData("daily", 1, 3, "2027-01-03")]
    [InlineData("weekly", 1, null, "2026-12-31")]
    [InlineData("weekly", 1, null, "0001-01-01")]
    [InlineData("weekly", 1, null, "9999-12-31")]
    public void InvalidRecurrenceShapeIsRejected(string? frequency, int? interval, int? count, string? until)
    {
        var item = AllDay("2027-01-01", "2027-01-02", "daily");
        item.RecurrenceFrequency = frequency;
        item.RecurrenceInterval = interval;
        item.RecurrenceCount = count;
        item.RecurrenceUntilDate = until is null ? null : Date(until);
        Assert.False(CalendarRecurrenceEngine.IsValid(item));
        var result = CalendarRecurrenceEngine.Expand(item, Window("2027-01-01", "2027-01-05"));
        Assert.Equal(RecurrenceExpansionStatus.InvalidInput, result.Status);
        Assert.Empty(result.Occurrences);
    }

    [Fact]
    public void NonRecurringAndUnsupportedDurationOrTimeZoneAreRejectedBySeriesEngine()
    {
        Assert.False(CalendarRecurrenceEngine.IsValid(new CalendarEvent()));
        Assert.False(CalendarRecurrenceEngine.IsValid(AllDay("2027-01-01", "2027-02-02", "weekly")));
        Assert.False(CalendarRecurrenceEngine.IsValid(Timed("2027-01-01T00:00:00Z",
            "2027-02-02T00:00:00Z", "weekly")));
        var item = Timed("2027-01-01T06:00:00Z", "2027-01-01T07:00:00Z", "daily");
        item.TimeZoneId = "Not/AZone";
        Assert.False(CalendarRecurrenceEngine.IsValid(item));
        item.TimeZoneId = "UTC";
        item.StartDate = Date("2027-01-01");
        Assert.False(CalendarRecurrenceEngine.IsValid(item));
    }

    [Fact]
    public void NearMaximumDateStopsGracefullyRatherThanOverflowing()
    {
        var item = AllDay("9999-12-01", "9999-12-02", "daily");
        AssertDates(Expand(item, "9999-12-28", "9999-12-30"), "9999-12-28", "9999-12-29");
    }

    [Fact]
    public void ExpansionReportsConsumedCandidateBudgetAndReturnsNoPartialResults()
    {
        var item = AllDay("2027-01-01", "2027-01-02", "daily");
        var range = Window("2027-01-01", "2027-01-05");
        var bounded = CalendarRecurrenceEngine.Expand(item, range, candidateLimit: 2);
        Assert.Equal(RecurrenceExpansionStatus.LimitExceeded, bounded.Status);
        Assert.Equal(2, bounded.CandidateChecks);
        Assert.Empty(bounded.Occurrences);
        var exact = CalendarRecurrenceEngine.Expand(item, range, candidateLimit: 4);
        Assert.Equal(RecurrenceExpansionStatus.Success, exact.Status);
        Assert.Equal(4, exact.CandidateChecks);
        AssertDates(exact.Occurrences, "2027-01-01", "2027-01-02", "2027-01-03", "2027-01-04");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
        {
            CalendarRecurrenceEngine.Expand(item, range, cancellationToken: cancelled.Token);
        });
    }
}
