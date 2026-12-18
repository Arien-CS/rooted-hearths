using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RootedHearths.Api.Data;

namespace RootedHearths.Api.Identity;

/// <summary>
/// Internal issuance service. Do not expose this service as a public endpoint
/// until confirmation, durable abuse controls and authorization are implemented.
/// </summary>
public class ContactVerificationService(
    RootedHearthsDbContext database,
    UserManager<ApplicationUser> users,
    ILookupNormalizer normalizer,
    IContactVerificationDelivery delivery,
    TimeProvider clock)
{
    public async Task<ContactChallengeIssueResult> IssueAsync(
        Guid userId, ContactVerificationChannel channel,
        CancellationToken cancellationToken = default)
    {
        if (channel is not (ContactVerificationChannel.Email or ContactVerificationChannel.Phone))
        {
            return new(ContactChallengeIssueStatus.InvalidChannel);
        }

        ContactVerificationChallenge challenge;
        string deliveryAddress;
        string secret;

        await using (var transaction = await database.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, cancellationToken))
        {
            // Lock the account first. Future confirmation and contact changes must
            // use the same lock order before reading or changing challenge state.
            var accounts = await database.Users.FromSqlInterpolated(
                $"""
                SELECT * FROM "AspNetUsers"
                WHERE "Id" = {userId}
                FOR UPDATE
                """).AsNoTracking().ToListAsync(cancellationToken);

            var user = accounts.SingleOrDefault();
            if (user is null)
            {
                return new(ContactChallengeIssueStatus.NotFound);
            }

            if (channel == ContactVerificationChannel.Email
                ? user.EmailConfirmed : user.PhoneNumberConfirmed)
            {
                return new(ContactChallengeIssueStatus.AlreadyVerified);
            }

            if (string.IsNullOrWhiteSpace(user.SecurityStamp)
                || !TryGetDestination(user, channel, out var destination, out deliveryAddress))
            {
                return new(ContactChallengeIssueStatus.InvalidContact);
            }

            var current = await database.ContactVerificationChallenges.AsNoTracking()
                .SingleOrDefaultAsync(item =>
                    item.UserId == userId && item.Channel == channel,
                    cancellationToken);

            var now = clock.GetUtcNow();
            // PostgreSQL timestamps have microsecond precision.
            now = now.AddTicks(-(now.Ticks % 10));

            if (current is not null
                && now < current.CreatedAtUtc.AddSeconds(
                    ContactVerificationChallenge.ResendCooldownSeconds))
            {
                return new(ContactChallengeIssueStatus.Cooldown);
            }

            challenge = new ContactVerificationChallenge
            {
                UserId = userId,
                Channel = channel,
                Destination = destination,
                CreatedAtUtc = now,
                ExpiresAtUtc = now.AddMinutes(channel == ContactVerificationChannel.Email
                    ? ContactVerificationChallenge.EmailLifetimeMinutes
                    : ContactVerificationChallenge.PhoneLifetimeMinutes)
            };

            secret = await users.GenerateUserTokenAsync(
                user, TokenProvider(channel), TokenPurpose(challenge));

            // Reject a misconfigured provider rather than submitting an invalid secret.
            if (string.IsNullOrWhiteSpace(secret)
                || (channel == ContactVerificationChannel.Phone
                    && (secret.Length != 6 || secret.Any(c => c is < '0' or > '9'))))
            {
                throw new InvalidOperationException("Contact verification token provider is invalid.");
            }

            if (current is not null)
            {
                // A fresh ID binds each issuance to a distinct token purpose.
                await database.ContactVerificationChallenges
                    .Where(item => item.Id == current.Id)
                    .ExecuteDeleteAsync(cancellationToken);
            }

            database.ContactVerificationChallenges.Add(challenge);
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        // Never hold a database lock during external delivery. A failed or
        // canceled delivery does not undo the cooldown or resurrect an old challenge.
        try
        {
            await delivery.DeliverAsync(
                challenge.Id, channel, deliveryAddress, secret, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // A provider exception may contain sensitive contact or token data.
            // Do not expose or log it here.
            return new(ContactChallengeIssueStatus.DeliveryFailed);
        }

        return new(ContactChallengeIssueStatus.Issued,
            challenge.Id, challenge.ExpiresAtUtc);
    }

    private bool TryGetDestination(ApplicationUser user,
        ContactVerificationChannel channel,
        out string destination, out string deliveryAddress)
    {
        destination = string.Empty;
        deliveryAddress = string.Empty;

        if (channel == ContactVerificationChannel.Email)
        {
            if (user.Email is null
                || !ContactVerificationPolicy.TryNormalizeEmail(
                    user.Email, normalizer, out var normalized)
                || normalized is null
                || !string.Equals(normalized, user.NormalizedEmail, StringComparison.Ordinal))
            {
                return false;
            }

            destination = normalized;
            deliveryAddress = user.Email.Trim();
            return true;
        }

        if (user.PhoneNumber is null
            || !ContactVerificationPolicy.IsCanonicalPhone(user.PhoneNumber))
        {
            return false;
        }

        destination = user.PhoneNumber;
        deliveryAddress = user.PhoneNumber;
        return true;
    }

    private static string TokenProvider(ContactVerificationChannel channel) =>
        channel == ContactVerificationChannel.Email
            ? TokenOptions.DefaultProvider : TokenOptions.DefaultPhoneProvider;

    // Domain-separate these tokens from password reset, registration, MFA and
    // other contact changes. Hash the comparison value rather than putting the
    // raw contact into the purpose string. No secret is persisted.
    private static string TokenPurpose(ContactVerificationChallenge challenge)
    {
        var destinationHash = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(challenge.Destination)));

        return $"rooted-hearths:verify-current-contact:v1:{challenge.Id:N}:{challenge.Channel}:{destinationHash}";
    }
}

public enum ContactChallengeIssueStatus
{
    Issued,
    NotFound,
    InvalidChannel,
    InvalidContact,
    AlreadyVerified,
    Cooldown,
    DeliveryFailed
}

public record ContactChallengeIssueResult(
    ContactChallengeIssueStatus Status,
    Guid? ChallengeId = null,
    DateTimeOffset? ExpiresAtUtc = null);
