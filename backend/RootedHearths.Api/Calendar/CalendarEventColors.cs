namespace RootedHearths.Api.Calendar;

// Store semantic palette keys, never executable style values.
public static class CalendarEventColors
{
    public const string Default = "default";
    public const int MaxLength = 16;

    public static bool IsAllowed(string? color) =>
        color is Default or "blue" or "sage" or "rose" or "amber" or "violet" or "teal";

    internal const string CheckConstraint =
        "color IN ('default', 'blue', 'sage', 'rose', 'amber', 'violet', 'teal')";
}
