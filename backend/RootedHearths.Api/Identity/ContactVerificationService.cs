using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RootedHearths.Api.Data;
using Npgsql;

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
    // Ordinary account verification must never be used for pending registration.
    public Task<ContactChallengeIssueResult> IssueAsync(
        Guid userId, ContactVerificationChannel channel,
        CancellationToken cancellationToken = default) =>
        IssueCoreAsync(userId, channel, null, null, cancellationToken);

    public Task<ContactChallengeIssueResult> IssueForRegistrationAsync(
        Guid registrationId, string? registrationSecret, ContactVerificationChannel channel,
        CancellationToken cancellationToken = default) =>
        IssueCoreAsync(Guid.Empty, channel, registrationId, registrationSecret, cancellationToken);

    private async Task<ContactChallengeIssueResult> IssueCoreAsync(
        Guid userId, ContactVerificationChannel channel, Guid? registrationId,
        string? registrationSecret, CancellationToken cancellationToken)
    {
        if (channel is not (ContactVerificationChannel.Email or ContactVerificationChannel.Phone))
        {
            return new(ContactChallengeIssueStatus.InvalidChannel);
        }

        ContactVerificationChallenge challenge;
        string deliveryAddress;
        string secret;
        RegistrationSessionSnapshot? enrollment = null;

        await using (var transaction = await database.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, cancellationToken))
        {
            if (registrationId is Guid id)
            {
                enrollment = await LockEnrollmentAsync(id, registrationSecret, cancellationToken);
                if (enrollment is null)
                {
                    return new(ContactChallengeIssueStatus.NotFound);
                }

                // The account comes exclusively from the validated capability.
                userId = enrollment.UserId;
            }

            // Ordinary verification locks the account first. Enrollment already
            // holds the issuer, household, invitation, account and registration locks.
            var accounts = await database.Users.FromSqlInterpolated(
                $"""
                SELECT * FROM "AspNetUsers"
                WHERE "Id" = {userId}
                FOR UPDATE
                """).AsNoTracking().ToListAsync(cancellationToken);

            var user = accounts.SingleOrDefault();
            if (user is null || user.IsRegistrationPending != (enrollment is not null))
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

            await LockDestinationAsync(channel, destination, cancellationToken);
            now = TruncateUtc(clock.GetUtcNow());
            if (enrollment is not null && now >= enrollment.ExpiresAtUtc)
            {
                return new(ContactChallengeIssueStatus.NotFound);
            }

            if (current is not null && now < current.CreatedAtUtc.AddSeconds(
                ContactVerificationChallenge.ResendCooldownSeconds))
            {
                return new(ContactChallengeIssueStatus.Cooldown);
            }

            var budget = await ReadBudgetAsync(userId, channel, destination, now, cancellationToken);
            if (budget is null || budget.Any(item =>
                item.IssuedCount >= ContactVerificationRateLimit.MaximumIssuancesPerHour
                || item.FailedCount >= ContactVerificationRateLimit.MaximumFailuresPerHour))
            {
                return new(ContactChallengeIssueStatus.RateLimited);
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
                user, TokenProvider(channel), TokenPurpose(challenge, registrationId));

            // Reject a misconfigured provider rather than submitting an invalid secret.
            if (string.IsNullOrWhiteSpace(secret)
                || (channel == ContactVerificationChannel.Phone
                    && (secret.Length != 6 || secret.Any(c => c is < '0' or > '9'))))
            {
                throw new InvalidOperationException("Contact verification token provider is invalid.");
            }

            if (enrollment is not null && clock.GetUtcNow() >= enrollment.ExpiresAtUtc)
            {
                return new(ContactChallengeIssueStatus.NotFound);
            }

            if (current is not null)
            {
                // A fresh ID binds each issuance to a distinct token purpose.
                await database.ContactVerificationChallenges
                    .Where(item => item.Id == current.Id)
                    .ExecuteDeleteAsync(cancellationToken);
            }

            database.ContactVerificationChallenges.Add(challenge);
            foreach (var item in budget)
            {
                item.IssuedCount++;
            }
            await PersistBudgetAsync(budget, cancellationToken);
            AddAudit(challenge, ContactVerificationAuditAction.ChallengeIssued, now);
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

        // Stored challenge lifetimes retain their schema-defined duration, but a
        // pending registration cannot use a challenge after the session expires.
        var expiry = enrollment is not null && enrollment.ExpiresAtUtc < challenge.ExpiresAtUtc
            ? enrollment.ExpiresAtUtc : challenge.ExpiresAtUtc;
        return new(ContactChallengeIssueStatus.Issued, challenge.Id, expiry);
    }

    public Task<ContactChallengeConfirmStatus> ConfirmAsync(
        Guid userId, Guid challengeId, string? secret,
        CancellationToken cancellationToken = default) =>
        ConfirmCoreAsync(userId, challengeId, secret, null, null, cancellationToken);

    public Task<ContactChallengeConfirmStatus> ConfirmForRegistrationAsync(
        Guid registrationId, string? registrationSecret, Guid challengeId, string? secret,
        CancellationToken cancellationToken = default) =>
        ConfirmCoreAsync(Guid.Empty, challengeId, secret, registrationId, registrationSecret,
            cancellationToken);

    private async Task<ContactChallengeConfirmStatus> ConfirmCoreAsync(
        Guid userId, Guid challengeId, string? secret, Guid? registrationId,
        string? registrationSecret, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, cancellationToken);

        RegistrationSessionSnapshot? enrollment = null;
        if (registrationId is Guid id)
        {
            enrollment = await LockEnrollmentAsync(id, registrationSecret, cancellationToken);
            if (enrollment is null)
            {
                return ContactChallengeConfirmStatus.NotFound;
            }

            userId = enrollment.UserId;
        }

        // Same lock ordering as issuance.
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
        if (user.IsRegistrationPending != (enrollment is not null))
        {
            return ContactChallengeConfirmStatus.NotFound;
        }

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

        // Take the same destination lock used in issuance before reading shared budgets.
        await LockDestinationAsync(challenge.Channel, challenge.Destination, cancellationToken);
        now = TruncateUtc(clock.GetUtcNow());
        if (enrollment is not null && now >= enrollment.ExpiresAtUtc)
        {
            return ContactChallengeConfirmStatus.NotFound;
        }
        if (now < challenge.CreatedAtUtc || now >= challenge.ExpiresAtUtc)
        {
            return ContactChallengeConfirmStatus.Unavailable;
        }

        var budget = await ReadBudgetAsync(
            userId, challenge.Channel, challenge.Destination, now, cancellationToken);
        if (budget is null || budget.Any(item =>
            item.FailedCount >= ContactVerificationRateLimit.MaximumFailuresPerHour))
        {
            return ContactChallengeConfirmStatus.RateLimited;
        }

        // Count malformed submissions as failed attempts, without sending oversized
        // input to the token provider. Do not trim or normalize a submitted secret.
        var validShape = secret is { Length: > 0 and <= 4096 }
            && (challenge.Channel != ContactVerificationChannel.Phone
                || (secret.Length == 6 && secret.All(character => character is >= '0' and <= '9')));

        var verified = validShape && await users.VerifyUserTokenAsync(
            user, TokenProvider(challenge.Channel), TokenPurpose(challenge, registrationId), secret!);

        if (enrollment is not null && clock.GetUtcNow() >= enrollment.ExpiresAtUtc)
        {
            return ContactChallengeConfirmStatus.NotFound;
        }

        if (!verified)
        {
            var attempts = challenge.FailedAttempts + 1;
            await database.ContactVerificationChallenges
                .Where(item => item.Id == challenge.Id && item.UserId == userId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.FailedAttempts, attempts), cancellationToken);

            foreach (var item in budget)
            {
                item.FailedCount++;
            }
            await PersistBudgetAsync(budget, cancellationToken);
            AddAudit(challenge, ContactVerificationAuditAction.FailedConfirmation, now);
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return attempts >= ContactVerificationChallenge.MaximumFailedAttempts
                ? ContactChallengeConfirmStatus.AttemptsExhausted
                : ContactChallengeConfirmStatus.InvalidSecret;
        }

        // The destination lock remains held; the partial unique indexes also
        // protect against writers that do not participate in this lock protocol.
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
        if (enrollment is not null && now >= enrollment.ExpiresAtUtc)
        {
            return ContactChallengeConfirmStatus.NotFound;
        }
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
        IdentityResult update;
        try
        {
            update = await users.UpdateAsync(user);
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: "UX_AspNetUsers_VerifiedEmail" or "UX_AspNetUsers_VerifiedPhone"
            })
        {
            database.Entry(user).State = EntityState.Detached;
            return ContactChallengeConfirmStatus.ContactInUse;
        }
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

        AddAudit(challenge, ContactVerificationAuditAction.ContactConfirmed, now);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ContactChallengeConfirmStatus.Confirmed;
    }

    private Task<RegistrationSessionSnapshot?> LockEnrollmentAsync(
        Guid registrationId, string? registrationSecret, CancellationToken cancellationToken)
    {
        // The verification operation owns the transaction; the validator must
        // participate in it so authorization cannot change before the write.
        var registrations = new InvitationRegistrationService(database, users, normalizer, clock);
        return registrations.LockValidatedSessionAsync(
            registrationId, registrationSecret, cancellationToken);
    }

    private static DateTimeOffset TruncateUtc(DateTimeOffset timestamp)
    {
        var utc = timestamp.ToUniversalTime();
        return utc.AddTicks(-(utc.Ticks % 10));
    }

    private Task<int> LockDestinationAsync(ContactVerificationChannel channel,
        string destination, CancellationToken cancellationToken)
    {
        var lockKey = $"rooted-hearths:confirmed-contact:v1:{channel}:{destination}";
        return database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
            cancellationToken);
    }

    private async Task<ContactVerificationRateLimit[]?> ReadBudgetAsync(
        Guid userId, ContactVerificationChannel channel, string destination,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var accountKey = userId.ToString("N");
        var destinationKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(destination)));
        var window = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        var existing = await database.ContactVerificationRateLimits.AsNoTracking()
            .Where(item => item.Channel == channel
                && ((item.Scope == ContactVerificationLimitScope.Account && item.ScopeKey == accountKey)
                    || (item.Scope == ContactVerificationLimitScope.Destination && item.ScopeKey == destinationKey)))
            .ToListAsync(cancellationToken);

        if (existing.Any(item => item.WindowStartUtc > window))
        {
            return null; // Fail closed after a clock rollback.
        }

        var scopes = new[] {
            (ContactVerificationLimitScope.Account, accountKey),
            (ContactVerificationLimitScope.Destination, destinationKey)
        };

        return scopes.Select(scope => existing.SingleOrDefault(item =>
                item.Scope == scope.Item1 && item.ScopeKey == scope.Item2
                && item.WindowStartUtc == window)
            ?? new ContactVerificationRateLimit
            {
                Scope = scope.Item1,
                ScopeKey = scope.Item2,
                Channel = channel,
                WindowStartUtc = window
            }).ToArray();
    }

    private async Task PersistBudgetAsync(ContactVerificationRateLimit[] budget,
        CancellationToken cancellationToken)
    {
        // Account row and destination advisory locks cover both budget scopes.
        foreach (var item in budget)
        {
            await database.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO contact_verification_rate_limits
                    (scope, scope_key, channel, window_start_utc, issued_count, failed_count)
                VALUES ({item.Scope.ToString()}, {item.ScopeKey}, {item.Channel.ToString()},
                    {item.WindowStartUtc}, {item.IssuedCount}, {item.FailedCount})
                ON CONFLICT (scope, scope_key, channel) DO UPDATE
                SET window_start_utc = EXCLUDED.window_start_utc,
                    issued_count = EXCLUDED.issued_count,
                    failed_count = EXCLUDED.failed_count
                """, cancellationToken);
        }
    }

    private void AddAudit(ContactVerificationChallenge challenge,
        ContactVerificationAuditAction action, DateTimeOffset now)
    {
        database.ContactVerificationAuditEvents.Add(new ContactVerificationAuditEvent
        {
            UserId = challenge.UserId,
            ChallengeId = challenge.Id,
            Channel = challenge.Channel,
            Action = action,
            OccurredAtUtc = now
        });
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
    private static string TokenPurpose(ContactVerificationChallenge challenge, Guid? registrationId)
    {
        var destinationHash = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(challenge.Destination)));

        return registrationId is Guid id
            ? $"rooted-hearths:verify-enrollment-contact:v1:{id:N}:{challenge.Id:N}:{challenge.Channel}:{destinationHash}"
            : $"rooted-hearths:verify-current-contact:v1:{challenge.Id:N}:{challenge.Channel}:{destinationHash}";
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
    RateLimited,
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
    RateLimited,
    ContactInUse,
    AccountUpdateFailed
}
