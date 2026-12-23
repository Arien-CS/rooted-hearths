namespace RootedHearths.Api.Identity;

public enum ContactVerificationChannel
{
    Email,
    Phone
}

/// <summary>
/// Provider-neutral delivery port for future contact verification challenges.
/// Delivery is not evidence of contact ownership and must never confirm a contact.
/// </summary>
public interface IContactVerificationDelivery
{
    /// <summary>
    /// Submit a previously generated verification secret to the selected channel.
    /// The challenge ID permits the sender to construct a link or correlate a message.
    /// The destination must be validated by the caller. Phone destinations use canonical
    /// E.164 format; email destinations use the validated email delivery address,
    /// rather than a case-normalized Identity comparison value.
    /// A successful call means only that delivery was submitted, not that the recipient
    /// received it or proved control of the destination.
    /// Implementations must not log or otherwise disclose the destination or verification
    /// secret except when necessary to deliver to the intended recipient.
    /// </summary>
    Task DeliverAsync(
        Guid challengeId,
        ContactVerificationChannel channel,
        string destination,
        string verificationSecret,
        CancellationToken cancellationToken = default);
}
