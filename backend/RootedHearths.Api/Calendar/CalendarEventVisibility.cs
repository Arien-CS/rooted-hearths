namespace RootedHearths.Api.Calendar;

public static class CalendarEventVisibility
{
    public const string Shared = "shared";
    public const string Private = "private";
    public const int MaxLength = 16;
    public const string CheckConstraint = "visibility IN ('shared', 'private')";

    public static bool IsAllowed(string? value) => value is Shared or Private;
}
