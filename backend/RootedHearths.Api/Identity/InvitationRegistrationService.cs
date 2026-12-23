using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RootedHearths.Api.Data;
using RootedHearths.Api.Households;

namespace RootedHearths.Api.Identity;

/// <summary>
/// Starts invitation-bound enrollment. Does not sign in, send verification
/// messages, accept an invitation, or expose an HTTP endpoint.
/// </summary>
public sealed class InvitationRegistrationService(
    RootedHearthsDbContext database,
    UserManager<ApplicationUser> users,
    ILookupNormalizer normalizer,
    TimeProvider clock)
{
    public async Task<RegistrationStartResult> BeginAsync(
        string? invitationToken, string? displayName, string? email,
        string? phoneNumber, CancellationToken cancellationToken = default)
    {
        if (displayName is null || displayName.Any(char.IsControl)
            || displayName.Trim().Length is < 1 or > 100
            || email is null || phoneNumber is null
            || !ContactVerificationPolicy.TryNormalizeEmail(email, normalizer, out var normalizedEmail)
            || normalizedEmail is null
            || !ContactVerificationPolicy.IsCanonicalPhone(phoneNumber))
        {
            return new(RegistrationStartStatus.InvalidInput);
        }

        if (invitationToken is not { Length: 43 }
            || invitationToken.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '-' or '_')))
        {
            return new(RegistrationStartStatus.Unavailable);
        }

        var digest = HouseholdInvitationService.HashToken(invitationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, cancellationToken);

        // Discover the issuer without locking the invitation first. Match the
        // existing household mutation lock order: user, household/member, invite.
        var candidate = await database.HouseholdInvitations.AsNoTracking()
            .Where(item => item.TokenHash == digest)
            .Select(item => new { item.Id, item.HouseholdId, item.CreatedByUserId })
            .SingleOrDefaultAsync(cancellationToken);

        if (candidate is null)
        {
            return new(RegistrationStartStatus.Unavailable);
        }

        var invitation = await LockInvitationAsync(candidate.Id, candidate.HouseholdId,
            candidate.CreatedByUserId, cancellationToken);
        var now = clock.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % 10));

        if (invitation is null || invitation.ReinstatementRemovalEventId is not null
            || invitation.TokenHash != digest || invitation.CreatedAtUtc > now
            || invitation.ExpiresAtUtc <= now
            || invitation.AcceptedAtUtc is not null || invitation.RevokedAtUtc is not null
            || (invitation.NormalizedEmail is null && invitation.PhoneNumber is null)
            || (invitation.NormalizedEmail is not null
                && !string.Equals(invitation.NormalizedEmail, normalizedEmail, StringComparison.Ordinal))
            || (invitation.PhoneNumber is not null
                && !string.Equals(invitation.PhoneNumber, phoneNumber, StringComparison.Ordinal)))
        {
            return new(RegistrationStartStatus.Unavailable);
        }

        // Never return or replace an existing capability, even if its holder
        // has abandoned enrollment. Expiration cleanup is a separate operation.
        if (await database.PendingRegistrations.AnyAsync(
            item => item.InvitationId == invitation.Id, cancellationToken))
        {
            return new(RegistrationStartStatus.Unavailable);
        }

        var trimmedEmail = email.Trim();
        var normalizedName = normalizer.NormalizeName(trimmedEmail);

        if (await database.Users.AnyAsync(user =>
            user.NormalizedEmail == normalizedEmail
            || user.NormalizedUserName == normalizedName
            || (user.PhoneNumberConfirmed && user.PhoneNumber == phoneNumber),
            cancellationToken))
        {
            return new(RegistrationStartStatus.Unavailable);
        }

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = trimmedEmail,
            Email = trimmedEmail,
            PhoneNumber = phoneNumber,
            DisplayName = displayName.Trim(),
            CreatedAtUtc = now,
            IsRegistrationPending = true,
            EmailConfirmed = false,
            PhoneNumberConfirmed = false
        };

        try
        {
            // The passwordless overload is intentional; a pending user cannot
            // sign in until both contacts are verified and enrollment finalized.
            var created = await users.CreateAsync(user);
            if (!created.Succeeded)
            {
                return new(RegistrationStartStatus.Unavailable);
            }

            var secret = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            var registration = new PendingRegistration
            {
                UserId = user.Id,
                InvitationId = invitation.Id,
                SessionTokenHash = HouseholdInvitationService.HashToken(secret),
                CreatedAtUtc = now,
                ExpiresAtUtc = now.AddHours(PendingRegistration.LifetimeHours)
            };

            database.PendingRegistrations.Add(registration);
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new(RegistrationStartStatus.Started,
                new RegistrationCapability(registration.Id, secret,
                    registration.ExpiresAtUtc < invitation.ExpiresAtUtc
                        ? registration.ExpiresAtUtc : invitation.ExpiresAtUtc));
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A concurrent account or registration insert won the race.
            // Disposing the uncommitted transaction rolls back both inserts.
            return new(RegistrationStartStatus.Unavailable);
        }
    }

    /// <summary>
    /// Finalizes a verified pending account and consumes its capability atomically.
    /// It does not sign in or accept the household invitation.
    /// </summary>
    public async Task<RegistrationActivationStatus> ActivateAsync(
        Guid registrationId, string? secret, string? password,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, cancellationToken);

        var snapshot = await LockValidatedSessionAsync(registrationId, secret, cancellationToken);
        if (snapshot is null)
        {
            return RegistrationActivationStatus.Unavailable;
        }

        if (!snapshot.EmailConfirmed || !snapshot.PhoneConfirmed)
        {
            return RegistrationActivationStatus.VerificationRequired;
        }

        // Match the existing login endpoint's input bound; Identity enforces
        // the configured minimum length and any other password validators.
        if (string.IsNullOrEmpty(password) || password.Length > 128)
        {
            return RegistrationActivationStatus.InvalidPassword;
        }

        var account = await database.Users.SingleOrDefaultAsync(
            item => item.Id == snapshot.UserId, cancellationToken);
        if (account is null)
        {
            return RegistrationActivationStatus.Unavailable;
        }

        // Refresh an existing tracked entity, if any, while the lock is held.
        await database.Entry(account).ReloadAsync(cancellationToken);
        if (!account.IsRegistrationPending || account.PasswordHash is not null
            || !account.EmailConfirmed || !account.PhoneNumberConfirmed)
        {
            return RegistrationActivationStatus.Unavailable;
        }

        var committed = false;
        try
        {
            foreach (var validator in users.PasswordValidators)
            {
                var validation = await validator.ValidateAsync(users, account, password);
                if (!validation.Succeeded)
                {
                    return RegistrationActivationStatus.InvalidPassword;
                }
            }

            // Identity will validate again, hash the password and rotate the
            // security stamp. The pending flag must change in the SAME user
            // update because the database prohibits a pending password hash.
            // The shared transaction prevents a partially activated account.
            account.IsRegistrationPending = false;
            var result = await users.AddPasswordAsync(account, password);
            if (!result.Succeeded)
            {
                return RegistrationActivationStatus.AccountUpdateFailed;
            }

            var now = clock.GetUtcNow();
            now = now.AddTicks(-(now.Ticks % 10));

            // Password hashing may take time. Never complete after the effective
            // session deadline even if it was valid before hashing started.
            if (now >= snapshot.ExpiresAtUtc)
            {
                return RegistrationActivationStatus.Unavailable;
            }

            var digest = HouseholdInvitationService.HashToken(secret!);
            var consumed = await database.PendingRegistrations
                .Where(item => item.Id == registrationId
                    && item.UserId == account.Id && item.SessionTokenHash == digest
                    && item.CompletedAtUtc == null && item.CancelledAtUtc == null
                    && item.CreatedAtUtc <= now && item.ExpiresAtUtc > now)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.CompletedAtUtc, (DateTimeOffset?)now)
                    .SetProperty(item => item.SessionTokenHash, (string?)null),
                    cancellationToken);

            if (consumed != 1)
            {
                return RegistrationActivationStatus.Unavailable;
            }

            // Preserve consumed challenges and audit evidence, but revoke any
            // outstanding challenge from enrollment before activating the user.
            await database.ContactVerificationChallenges
                .Where(item => item.UserId == account.Id && item.ConsumedAtUtc == null
                    && item.RevokedAtUtc == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.RevokedAtUtc,
                    item => (DateTimeOffset?)(item.CreatedAtUtc > now ? item.CreatedAtUtc : now)),
                    cancellationToken);

            await transaction.CommitAsync(cancellationToken);
            committed = true;
            return RegistrationActivationStatus.Activated;
        }
        finally
        {
            if (!committed)
            {
                // A failed or expired finalization rolls back the transaction.
                // Do not leave changed password/account state tracked for a
                // later unrelated SaveChanges in the same scope.
                database.Entry(account).State = EntityState.Detached;
            }
        }
    }

    /// <summary>
    /// Returns a point-in-time enrollment status, never an authenticated session.
    /// Future mutations must use the locked validation helper in their own
    /// transaction rather than relying on this snapshot.
    /// </summary>
    public async Task<RegistrationSessionSnapshot?> ValidateAsync(
        Guid registrationId, string? secret, CancellationToken cancellationToken = default)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        var snapshot = await LockValidatedSessionAsync(registrationId, secret, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return snapshot;
    }

    // Required lock order for future enrollment mutations and cleanup:
    // issuer, household/membership, invitation, pending user, registration.
    // The caller owns the transaction and must retain these locks until its
    // mutation commits. Do not call a service that opens a nested transaction.
    internal async Task<RegistrationSessionSnapshot?> LockValidatedSessionAsync(
        Guid registrationId, string? secret, CancellationToken cancellationToken = default)
    {
        if (database.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Registration validation requires a transaction.");
        }

        if (registrationId == Guid.Empty || secret is not { Length: 43 }
            || secret.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '-' or '_')))
        {
            return null;
        }

        var digest = HouseholdInvitationService.HashToken(secret);
        var candidate = await (
            from registration in database.PendingRegistrations.AsNoTracking()
            join invitation in database.HouseholdInvitations.AsNoTracking()
                on registration.InvitationId equals invitation.Id
            where registration.Id == registrationId && registration.SessionTokenHash == digest
                && registration.CompletedAtUtc == null && registration.CancelledAtUtc == null
            select new
            {
                registration.UserId, registration.InvitationId,
                invitation.HouseholdId, invitation.CreatedByUserId
            }).SingleOrDefaultAsync(cancellationToken);

        if (candidate is null)
        {
            return null;
        }

        var lockedInvitation = await LockInvitationAsync(candidate.InvitationId,
            candidate.HouseholdId, candidate.CreatedByUserId, cancellationToken);

        if (lockedInvitation is null || lockedInvitation.ReinstatementRemovalEventId is not null)
        {
            return null;
        }

        var pendingUsers = await database.Users.FromSqlInterpolated(
            $"""
            SELECT u.* FROM "AspNetUsers" AS u
            WHERE u."Id" = {candidate.UserId}
            FOR UPDATE OF u
            """).AsNoTracking().ToListAsync(cancellationToken);
        var pendingUser = pendingUsers.SingleOrDefault();

        var registrations = await database.PendingRegistrations.FromSqlInterpolated(
            $"""
            SELECT r.* FROM pending_registrations AS r
            WHERE r.id = {registrationId}
                AND r.user_id = {candidate.UserId}
                AND r.invitation_id = {candidate.InvitationId}
                AND r.session_token_hash = {digest}
            FOR UPDATE OF r
            """).AsNoTracking().ToListAsync(cancellationToken);
        var lockedRegistration = registrations.SingleOrDefault();
        var now = clock.GetUtcNow();

        // Recheck after acquiring all locks, not against the initial lookup.
        if (lockedRegistration is null || lockedRegistration.CompletedAtUtc is not null
            || lockedRegistration.CancelledAtUtc is not null
            || lockedRegistration.CreatedAtUtc > now || lockedRegistration.ExpiresAtUtc <= now
            || lockedInvitation.CreatedAtUtc > now || lockedInvitation.ExpiresAtUtc <= now
            || lockedInvitation.AcceptedAtUtc is not null || lockedInvitation.RevokedAtUtc is not null
            || pendingUser is null || !pendingUser.IsRegistrationPending
            || pendingUser.PasswordHash is not null || pendingUser.Email is null
            || pendingUser.PhoneNumber is null
            || !ContactVerificationPolicy.TryNormalizeEmail(
                pendingUser.Email, normalizer, out var normalizedEmail)
            || normalizedEmail is null
            || !string.Equals(pendingUser.NormalizedEmail, normalizedEmail, StringComparison.Ordinal)
            || !ContactVerificationPolicy.IsCanonicalPhone(pendingUser.PhoneNumber)
            || (lockedInvitation.NormalizedEmail is null && lockedInvitation.PhoneNumber is null)
            || (lockedInvitation.NormalizedEmail is not null
                && !string.Equals(lockedInvitation.NormalizedEmail, normalizedEmail, StringComparison.Ordinal))
            || (lockedInvitation.PhoneNumber is not null
                && !string.Equals(lockedInvitation.PhoneNumber, pendingUser.PhoneNumber, StringComparison.Ordinal)))
        {
            return null;
        }

        return new RegistrationSessionSnapshot(lockedRegistration.Id, pendingUser.Id,
            pendingUser.EmailConfirmed, pendingUser.PhoneNumberConfirmed,
            lockedRegistration.ExpiresAtUtc < lockedInvitation.ExpiresAtUtc
                ? lockedRegistration.ExpiresAtUtc : lockedInvitation.ExpiresAtUtc);
    }

    // Must be called inside the caller's enrollment transaction.
    private async Task<HouseholdInvitation?> LockInvitationAsync(Guid invitationId,
        Guid householdId, Guid issuerId, CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT 1 FROM "AspNetUsers"
            WHERE "Id" = {issuerId}
            FOR UPDATE
            """, cancellationToken);

        var managers = await database.HouseholdMemberships.FromSqlInterpolated(
            $"""
            SELECT m.*
            FROM household_memberships AS m
            INNER JOIN households AS h ON m.household_id = h.id
            WHERE m.user_id = {issuerId}
                AND m.household_id = {householdId}
                AND m.status = 'Active'
                AND h.deleted_at_utc IS NULL
            FOR UPDATE OF h, m
            """).AsNoTracking().ToListAsync(cancellationToken);

        if (managers.SingleOrDefault()?.Role is not
            (HouseholdRole.Owner or HouseholdRole.Administrator))
        {
            return null;
        }

        var invitations = await database.HouseholdInvitations.FromSqlInterpolated(
            $"""
            SELECT i.* FROM household_invitations AS i
            WHERE i.id = {invitationId}
                AND i.household_id = {householdId}
                AND i.created_by_user_id = {issuerId}
            FOR UPDATE OF i
            """).AsNoTracking().ToListAsync(cancellationToken);

        return invitations.SingleOrDefault();
    }

}

public enum RegistrationStartStatus
{
    Started,
    InvalidInput,
    Unavailable
}

public sealed record RegistrationStartResult(
    RegistrationStartStatus Status, RegistrationCapability? Capability = null)
{
    public override string ToString() => $"{nameof(RegistrationStartResult)} ({Status})";
}

public sealed record RegistrationCapability(
    Guid RegistrationId, string Secret, DateTimeOffset ExpiresAtUtc)
{
    public override string ToString() => $"{nameof(RegistrationCapability)} (secret redacted)";
}

/// <summary>
/// Backend-only snapshot. It grants no normal session or household access,
/// and is not a reusable authorization decision for later writes.
/// </summary>
public sealed record RegistrationSessionSnapshot(
    Guid RegistrationId, Guid UserId, bool EmailConfirmed, bool PhoneConfirmed,
    DateTimeOffset ExpiresAtUtc);


public enum RegistrationActivationStatus
{
    Activated,
    Unavailable,
    VerificationRequired,
    InvalidPassword,
    AccountUpdateFailed
}
