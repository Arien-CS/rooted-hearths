using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RootedHearths.Api.Data;

namespace RootedHearths.Api.Identity;

/// <summary>
/// Internal contact verification service. Do not expose this service as a public endpoint
/// until durable abuse controls, account uniqueness and authorization are implemented.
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

    public async Task<ContactChallengeConfirmStatus> ConfirmAsync(
        Guid userId, Guid challengeId, string? secret,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, cancellationToken);

        // Same account-first lock order as issuance.
        var accounts = await database.Users.FromSqlInterpolated(
            $"""
            SELECT * FROM "AspNetUsers"
            WHERE "Id" = {userId}
            FOR UPDATE
            """).AsTracking().ToListAsync(cancellationToken);

        var user = accounts.SingleOrDefault();
        if (user is null)
        {
            return ContactChallengeConfirmStatus.NotFound;
        }

        // Refresh any tracked account values while the account lock is held.
        await database.Entry(user).ReloadAsync(cancellationToken);

        var challenges = await database.ContactVerificationChallenges.FromSqlInterpolated(
            $"""
            SELECT * FROM contact_verification_challenges
            WHERE id = {challengeId} AND user_id = {userId}
            FOR UPDATE
            """).AsNoTracking().ToListAsync(cancellationToken);

        var challenge = challenges.SingleOrDefault();
        if (challenge is null)
        {
            return ContactChallengeConfirmStatus.NotFound;
        }

        var now = clock.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % 10));

        if (challenge.ConsumedAtUtc is not null || challenge.RevokedAtUtc is not null
            || now < challenge.CreatedAtUtc || now >= challenge.ExpiresAtUtc)
        {
            return ContactChallengeConfirmStatus.Unavailable;
        }

        if (challenge.FailedAttempts >= ContactVerificationChallenge.MaximumFailedAttempts)
        {
            return ContactChallengeConfirmStatus.AttemptsExhausted;
        }

        if (challenge.Channel is not (ContactVerificationChannel.Email or ContactVerificationChannel.Phone)
            || (challenge.Channel == ContactVerificationChannel.Email
                ? user.EmailConfirmed : user.PhoneNumberConfirmed)
            || string.IsNullOrWhiteSpace(user.SecurityStamp)
            || !TryGetDestination(user, challenge.Channel, out var currentDestination, out _)
            || !string.Equals(currentDestination, challenge.Destination, StringComparison.Ordinal))
        {
            return ContactChallengeConfirmStatus.Unavailable;
        }

        // Count malformed submissions as failed attempts, without sending oversized
        // input to the token provider. Do not trim or normalize a submitted secret.
        var validShape = secret is { Length: > 0 and <= 4096 }
            && (challenge.Channel != ContactVerificationChannel.Phone
                || (secret.Length == 6 && secret.All(character => character is >= '0' and <= '9')));

        var verified = validShape && await users.VerifyUserTokenAsync(
            user, TokenProvider(challenge.Channel), TokenPurpose(challenge), secret!);

        if (!verified)
        {
            var attempts = challenge.FailedAttempts + 1;
            await database.ContactVerificationChallenges
                .Where(item => item.Id == challenge.Id && item.UserId == userId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.FailedAttempts, attempts), cancellationToken);

            await transaction.CommitAsync(cancellationToken);

            return attempts >= ContactVerificationChallenge.MaximumFailedAttempts
                ? ContactChallengeConfirmStatus.AttemptsExhausted
                : ContactChallengeConfirmStatus.InvalidSecret;
        }

        // Serialize claims of the same contact across different accounts in this
        // service. Database uniqueness and other contact writers remain release gates.
        // A hash collision only causes unnecessary serialization, never a match.
        var contactLock = $"rooted-hearths:confirmed-contact:v1:{challenge.Channel}:{challenge.Destination}";
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({contactLock}, 0))",
            cancellationToken);

        var duplicate = challenge.Channel == ContactVerificationChannel.Email
            ? await database.Users.AnyAsync(candidate => candidate.Id != userId
                && candidate.EmailConfirmed && candidate.NormalizedEmail == challenge.Destination,
                cancellationToken)
            : await database.Users.AnyAsync(candidate => candidate.Id != userId
                && candidate.PhoneNumberConfirmed && candidate.PhoneNumber == challenge.Destination,
                cancellationToken);

        if (duplicate)
        {
            return ContactChallengeConfirmStatus.ContactInUse;
        }

        // The contact lock may have waited. Recheck the deadline before consumption.
        now = clock.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % 10));
        if (now < challenge.CreatedAtUtc || now >= challenge.ExpiresAtUtc)
        {
            return ContactChallengeConfirmStatus.Unavailable;
        }

        if (challenge.Channel == ContactVerificationChannel.Email)
        {
            user.EmailConfirmed = true;
        }
        else
        {
            user.PhoneNumberConfirmed = true;
        }

        // The scoped UserManager uses the same DbContext and transaction.
        // Leave the security stamp unchanged so confirming one channel does not
        // invalidate an independently issued token for the other channel.
        var update = await users.UpdateAsync(user);
        if (!update.Succeeded)
        {
            // Do not leave a failed confirmation pending in the change tracker.
            database.Entry(user).State = EntityState.Detached;
            return ContactChallengeConfirmStatus.AccountUpdateFailed;
        }

        var consumed = await database.ContactVerificationChallenges
            .Where(item => item.Id == challenge.Id && item.UserId == userId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.ConsumedAtUtc, (DateTimeOffset?)now),
                cancellationToken);

        if (consumed != 1)
        {
            throw new InvalidOperationException("Verification challenge could not be consumed.");
        }

        await transaction.CommitAsync(cancellationToken);
        return ContactChallengeConfirmStatus.Confirmed;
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


public enum ContactChallengeConfirmStatus
{
    Confirmed,
    NotFound,
    Unavailable,
    InvalidSecret,
    AttemptsExhausted,
    ContactInUse,
    AccountUpdateFailed
}
