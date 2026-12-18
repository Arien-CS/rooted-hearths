namespace RootedHearths.Api.Identity;

public enum ContactVerificationLimitScope
{
    Account,
    Destination
}

/// <summary>Persistent fixed-hour issuance and failure budgets.</summary>
public class ContactVerificationRateLimit
{
    public const int MaximumIssuancesPerHour = 5;
    public const int MaximumFailuresPerHour = 10;

    public ContactVerificationLimitScope Scope { get; set; }
    // Account GUID in N format, or SHA-256 digest of the canonical destination.
    // Destination digests remain private and are not anonymized data.
    public string ScopeKey { get; set; } = string.Empty;
    public ContactVerificationChannel Channel { get; set; }
    public DateTimeOffset WindowStartUtc { get; set; }
    public int IssuedCount { get; set; }
    public int FailedCount { get; set; }
}
