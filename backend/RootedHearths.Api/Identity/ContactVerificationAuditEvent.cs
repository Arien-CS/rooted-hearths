namespace RootedHearths.Api.Identity;

public enum ContactVerificationAuditAction
{
    ChallengeIssued,
    FailedConfirmation,
    ContactConfirmed
}

/// <summary>Security metadata only; never stores contact values or secrets.</summary>
public class ContactVerificationAuditEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid ChallengeId { get; set; }
    public ContactVerificationChannel Channel { get; set; }
    public ContactVerificationAuditAction Action { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
}
