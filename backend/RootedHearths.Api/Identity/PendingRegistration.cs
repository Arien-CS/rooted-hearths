namespace RootedHearths.Api.Identity;

/// <summary>
/// Invitation-bound temporary account enrollment. The browser capability is
/// not a normal authenticated session and is stored only as a digest.
/// </summary>
public class PendingRegistration
{
    public const int LifetimeHours = 24;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid InvitationId { get; set; }
    public string? SessionTokenHash { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public DateTimeOffset? CancelledAtUtc { get; set; }
}
