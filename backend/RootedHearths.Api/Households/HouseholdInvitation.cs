namespace RootedHearths.Api.Households;

public class HouseholdInvitation
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid HouseholdId { get; set; }

    public Household Household { get; set; } = null!;

    public Guid CreatedByUserId { get; set; }

    // Only explicit reinstatement invitations are linked to a removal event.
    // The event binds this capability to one household, account and revocation.
    public Guid? ReinstatementRemovalEventId { get; set; }

    public string? NormalizedEmail { get; set; }

    // Canonical E.164 format; no formatting punctuation or whitespace.
    public string? PhoneNumber { get; set; }

    // Store the uppercase SHA-256 hex digest, never the raw invitation token.
    public string TokenHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset ExpiresAtUtc { get; set; }

    public DateTimeOffset? AcceptedAtUtc { get; set; }

    public Guid? AcceptedByUserId { get; set; }

    public DateTimeOffset? RevokedAtUtc { get; set; }

    public Guid? RevokedByUserId { get; set; }
}
