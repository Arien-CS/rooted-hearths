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

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT 1 FROM "AspNetUsers"
            WHERE "Id" = {candidate.CreatedByUserId}
            FOR UPDATE
            """, cancellationToken);

        var managers = await database.HouseholdMemberships.FromSqlInterpolated(
            $"""
            SELECT m.*
            FROM household_memberships AS m
            INNER JOIN households AS h ON m.household_id = h.id
            WHERE m.user_id = {candidate.CreatedByUserId}
                AND m.household_id = {candidate.HouseholdId}
                AND m.status = 'Active'
                AND h.deleted_at_utc IS NULL
            FOR UPDATE OF h, m
            """).AsNoTracking().ToListAsync(cancellationToken);

        if (managers.SingleOrDefault()?.Role is not
            (HouseholdRole.Owner or HouseholdRole.Administrator))
        {
            return new(RegistrationStartStatus.Unavailable);
        }

        var invitations = await database.HouseholdInvitations.FromSqlInterpolated(
            $"""
            SELECT i.* FROM household_invitations AS i
            WHERE i.id = {candidate.Id}
                AND i.household_id = {candidate.HouseholdId}
                AND i.created_by_user_id = {candidate.CreatedByUserId}
                AND i.token_hash = {digest}
            FOR UPDATE OF i
            """).AsNoTracking().ToListAsync(cancellationToken);

        var invitation = invitations.SingleOrDefault();
        var now = clock.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % 10));

        if (invitation is null || invitation.CreatedAtUtc > now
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
