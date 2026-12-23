using System.Net.Mail;
using Microsoft.AspNetCore.Identity;

namespace RootedHearths.Api.Identity;

/// <summary>
/// Common contact validation and verified recipient matching for Identity.
/// These checks do not perform verification, issue challenges, or accept invitations.
/// </summary>
public static class ContactVerificationPolicy
{
    /// <summary>
    /// Normalize an optional email address with the configured Identity normalizer.
    /// Null represents an omitted contact; blank or malformed input is invalid.
    /// </summary>
    public static bool TryNormalizeEmail(
        string? email,
        ILookupNormalizer normalizer,
        out string? normalized)
    {
        normalized = null;

        if (email is null)
        {
            return true;
        }

        // Reject control characters before trimming, including CR/LF and NUL.
        if (normalizer is null || email.Any(char.IsControl))
        {
            return false;
        }

        var trimmed = email.Trim();

        if (trimmed.Length is < 1 or > 256)
        {
            return false;
        }

        try
        {
            if (!MailAddress.TryCreate(trimmed, out var address)
                || !string.Equals(address.Address, trimmed, StringComparison.Ordinal))
            {
                return false;
            }

            var result = normalizer.NormalizeEmail(trimmed);

            if (result is not { Length: <= 256 }
                || string.IsNullOrWhiteSpace(result)
                || result.Any(char.IsControl))
            {
                return false;
            }

            normalized = result;
            return true;
        }
        catch (ArgumentException)
        {
            // Invalid Unicode input or normalization must not become an API error.
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Validate an optional canonical E.164 phone number. Null means omitted.
    /// No formatting or whitespace is normalized here.
    /// </summary>
    public static bool IsCanonicalPhone(string? phone)
    {
        if (phone is null)
        {
            return true;
        }

        if (phone.Length is < 3 or > 16
            || phone[0] != '+' || phone[1] is < '1' or > '9')
        {
            return false;
        }

        return !phone.Skip(2).Any(character => character is < '0' or > '9');
    }

    /// <summary>
    /// Check whether the user's confirmed Identity contacts match every specified
    /// invitation contact. This is only one precondition for accepting an invitation.
    /// </summary>
    public static bool MatchesVerifiedRecipient(
        ApplicationUser user,
        string? normalizedEmail,
        string? phoneNumber,
        ILookupNormalizer normalizer)
    {
        if (user is null || normalizer is null
            || (normalizedEmail is null && phoneNumber is null))
        {
            return false;
        }

        if (normalizedEmail is not null)
        {
            // Do not trust the persisted normalized value alone. Validate the invitation
            // contact, the user's actual email, and the normalized Identity value.
            if (!user.EmailConfirmed
                || user.Email is null
                || !TryNormalizeEmail(normalizedEmail, normalizer, out var target)
                || !string.Equals(target, normalizedEmail, StringComparison.Ordinal)
                || !TryNormalizeEmail(user.Email, normalizer, out var actual)
                || !string.Equals(actual, user.NormalizedEmail, StringComparison.Ordinal)
                || !string.Equals(actual, normalizedEmail, StringComparison.Ordinal))
            {
                return false;
            }
        }

        if (phoneNumber is not null)
        {
            if (!user.PhoneNumberConfirmed
                || !IsCanonicalPhone(phoneNumber)
                || !IsCanonicalPhone(user.PhoneNumber)
                || !string.Equals(user.PhoneNumber, phoneNumber, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
