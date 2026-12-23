using RootedHearths.Api.Calendar;
using Xunit;

namespace RootedHearths.Api.Tests;

public class CalendarValidationTests
{
    private static CalendarEventRequest Timed() => new(
        " Appointment ", null, null, false,
        "2027-03-14T01:00:00-06:00", "2027-03-14T04:00:00-05:00",
        "America/Chicago", null, null, null);

    [Fact]
    public void TimedEvent_ConvertsOffsetsToUtcAndPreservesZone()
    {
        var item = new CalendarEvent();
        Assert.True(CalendarValidation.TryApply(item, Timed()));
        Assert.Equal("Appointment", item.Title);
        Assert.Equal(new DateTimeOffset(2027, 3, 14, 7, 0, 0, TimeSpan.Zero), item.StartsAtUtc);
        Assert.Equal(new DateTimeOffset(2027, 3, 14, 9, 0, 0, TimeSpan.Zero), item.EndsAtUtc);
        Assert.Equal("America/Chicago", item.TimeZoneId);
        Assert.Null(item.StartDate);
    }

    [Theory]
    [InlineData("missing-offset")]
    [InlineData("invalid-zone")]
    [InlineData("windows-zone")]
    [InlineData("equal-time")]
    [InlineData("sub-microsecond")]
    [InlineData("mixed-date")]
    [InlineData("blank-title")]
    [InlineData("long-title")]
    [InlineData("long-description")]
    [InlineData("nul")]
    public void InvalidTimedEvent_IsRejected(string invalid)
    {
        var request = Timed();
        request = invalid switch
        {
            "missing-offset" => request with { StartsAtUtc = "2027-03-14T01:00:00" },
            "invalid-zone" => request with { TimeZoneId = "Not/AZone" },
            "windows-zone" => request with { TimeZoneId = "Central Standard Time" },
            "equal-time" => request with { EndsAtUtc = request.StartsAtUtc },
            "sub-microsecond" => request with { StartsAtUtc = "2027-03-14T07:00:00.0000001Z", EndsAtUtc = "2027-03-14T07:00:00.0000002Z" },
            "mixed-date" => request with { StartDate = "2027-03-14" },
            "blank-title" => request with { Title = " " },
            "long-title" => request with { Title = new string('x', 161) },
            "long-description" => request with { Description = new string('x', 4001) },
            "nul" => request with { Location = "bad\0location" },
            _ => throw new ArgumentOutOfRangeException(nameof(invalid))
        };
        Assert.False(CalendarValidation.TryApply(new CalendarEvent(), request));
    }

    [Fact]
    public void AllDayEvent_PreservesDatesAndRequiresExclusiveEnd()
    {
        var request = new CalendarEventRequest("All day", null, null, true,
            null, null, null, "2027-03-14", "2027-03-15", null);
        var item = new CalendarEvent();
        Assert.True(CalendarValidation.TryApply(item, request));
        Assert.Equal(new DateOnly(2027, 3, 14), item.StartDate);
        Assert.Equal(new DateOnly(2027, 3, 15), item.EndDateExclusive);
        Assert.Null(item.StartsAtUtc);
        Assert.False(CalendarValidation.TryApply(item, request with { EndDateExclusive = request.StartDate }));
        Assert.False(CalendarValidation.TryApply(item, request with { TimeZoneId = "UTC" }));
    }

    [Fact]
    public void ListWindow_RequiresBoundedDatesAndInstants()
    {
        Assert.NotNull(CalendarValidation.ParseRange("2027-03-01T06:00:00Z",
            "2027-04-01T05:00:00Z", "2027-03-01", "2027-04-01"));
        Assert.Null(CalendarValidation.ParseRange("2027-03-01T06:00:00Z",
            "2027-07-01T05:00:00Z", "2027-03-01", "2027-07-01"));
        Assert.Null(CalendarValidation.ParseRange(null, null, "2027-03-01", "2027-04-01"));
        Assert.Null(CalendarValidation.ParseRange("2027-03-01T06:00:00Z",
            "2027-04-01T05:00:00Z", "2027-04-01", "2027-03-01"));
    }

    [Theory]
    [InlineData("default")]
    [InlineData("blue")]
    [InlineData("sage")]
    [InlineData("rose")]
    [InlineData("amber")]
    [InlineData("violet")]
    [InlineData("teal")]
    public void CalendarColor_AllowedKeysArePersisted(string color)
    {
        var item = new CalendarEvent();
        Assert.True(CalendarValidation.TryApply(item, Timed() with { Color = color }));
        Assert.Equal(color, item.Color);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Sage")]
    [InlineData(" rose ")]
    [InlineData("#ff0000")]
    [InlineData("url(example.test)")]
    [InlineData("unknown")]
    public void CalendarColor_InvalidKeysAreRejectedBeforeChangingEvent(string color)
    {
        var item = new CalendarEvent { Title = "Original", Color = "teal" };
        Assert.False(CalendarValidation.TryApply(item, Timed() with { Color = color }));
        Assert.Equal("Original", item.Title);
        Assert.Equal("teal", item.Color);
    }

    [Fact]
    public void CalendarColor_OmittedPreservesDefaultOrExistingValueAndExplicitDefaultResets()
    {
        var item = new CalendarEvent();
        Assert.True(CalendarValidation.TryApply(item, Timed()));
        Assert.Equal(CalendarEventColors.Default, item.Color);
        Assert.True(CalendarValidation.TryApply(item, Timed() with { Color = "sage" }));
        Assert.True(CalendarValidation.TryApply(item, Timed() with { Title = "Edited by older client" }));
        Assert.Equal("sage", item.Color);
        Assert.True(CalendarValidation.TryApply(item, Timed() with { Color = CalendarEventColors.Default }));
        Assert.Equal(CalendarEventColors.Default, item.Color);
    }

    [Theory]
    [InlineData("shared")]
    [InlineData("private")]
    public void CalendarVisibility_RecognizedValuesArePersisted(string visibility)
    {
        var item = new CalendarEvent();
        Assert.True(CalendarValidation.TryApply(item, Timed() with { Visibility = visibility }));
        Assert.Equal(visibility, item.Visibility);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Private")]
    [InlineData(" private ")]
    [InlineData("public")]
    [InlineData("unknown")]
    public void CalendarVisibility_RejectsInvalidValuesBeforeChangingEvent(string visibility)
    {
        var item = new CalendarEvent { Title = "Original", Visibility = CalendarEventVisibility.Private };
        Assert.False(CalendarValidation.TryApply(item, Timed() with { Visibility = visibility }));
        Assert.Equal("Original", item.Title);
        Assert.Equal(CalendarEventVisibility.Private, item.Visibility);
    }

    [Fact]
    public void CalendarVisibility_OmittedOrNullNeverPublishesAnExistingPrivateEvent()
    {
        var item = new CalendarEvent();
        Assert.True(CalendarValidation.TryApply(item, Timed()));
        Assert.Equal(CalendarEventVisibility.Shared, item.Visibility);
        Assert.True(CalendarValidation.TryApply(item, Timed() with { Visibility = CalendarEventVisibility.Private }));
        Assert.True(CalendarValidation.TryApply(item, Timed() with { Title = "Older client edit", Visibility = null }));
        Assert.Equal(CalendarEventVisibility.Private, item.Visibility);
        Assert.True(CalendarValidation.TryApply(item, Timed() with { Visibility = CalendarEventVisibility.Shared }));
        Assert.Equal(CalendarEventVisibility.Shared, item.Visibility);
    }
}
