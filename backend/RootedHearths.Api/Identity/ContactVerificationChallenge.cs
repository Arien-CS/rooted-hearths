namespace RootedHearths.Api.Identity;

/// <summary>
/// Persistent state for verification of an account's current contact.
/// This record is not proof of ownership and contains no verification secret.
/// </summary>
public class ContactVerificationChallenge
{
    public const int EmailLifetimeMinutes = 30;
    public const int PhoneLifetimeMinutes = 5;
    public const int MaximumFailedAttempts = 5;
    public const int ResendCooldownSeconds = 60;

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid UserId { get; set; }

    public ContactVerificationChannel Channel { get; set; }

    // Identity-normalized email or canonical E.164 phone number.
    public string Destination { get; set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset ExpiresAtUtc { get; set; }

    public int FailedAttempts { get; set; }

    public DateTimeOffset? ConsumedAtUtc { get; set; }

    public DateTimeOffset? RevokedAtUtc { get; set; }
}
