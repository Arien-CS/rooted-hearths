using Microsoft.EntityFrameworkCore;
using RootedHearths.Api.Data;

namespace RootedHearths.Api.Identity;

/// <summary>
/// Backend maintenance only. Removes abandoned passwordless pending accounts;
/// never removes active users, completed registrations or invitations.
/// </summary>
public sealed class RegistrationCleanupService(
    RootedHearthsDbContext database, TimeProvider clock)
{
    public const int MaximumBatchSize = 100;

    // Bounded discovery for a future maintenance job. Every deletion is
    // independently revalidated under locks by PurgeAsync.
    public async Task<int> PurgeEligibleAsync(int batchSize = 50,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, MaximumBatchSize);

        var now = clock.GetUtcNow();
        var candidates = await (
            from registration in database.PendingRegistrations.AsNoTracking()
            join invitation in database.HouseholdInvitations.AsNoTracking()
                on registration.InvitationId equals invitation.Id
            join user in database.Users.AsNoTracking()
                on registration.UserId equals user.Id
            where registration.CompletedAtUtc == null && registration.CreatedAtUtc <= now
                && user.IsRegistrationPending && user.PasswordHash == null
                && (registration.CancelledAtUtc != null || registration.ExpiresAtUtc <= now
                    || invitation.ExpiresAtUtc <= now || invitation.RevokedAtUtc != null)
                && !database.HouseholdMemberships.Any(item => item.UserId == user.Id)
                && !database.HouseholdInvitations.Any(item => item.CreatedByUserId == user.Id
                    || item.AcceptedByUserId == user.Id || item.RevokedByUserId == user.Id)
                && !database.UserRoles.Any(item => item.UserId == user.Id)
                && !database.UserLogins.Any(item => item.UserId == user.Id)
                && !database.UserClaims.Any(item => item.UserId == user.Id)
            orderby registration.ExpiresAtUtc, registration.Id
            select registration.Id).Take(batchSize).ToListAsync(cancellationToken);

        var removed = 0;
        foreach (var id in candidates)
        {
            if (await PurgeAsync(id, cancellationToken))
            {
                removed++;
            }
        }
        return removed;
    }

    public async Task<bool> PurgeAsync(Guid registrationId,
        CancellationToken cancellationToken = default)
    {
        if (registrationId == Guid.Empty)
        {
            return false;
        }

        await using var transaction = await database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        var candidate = await (
            from registration in database.PendingRegistrations.AsNoTracking()
            join invitation in database.HouseholdInvitations.AsNoTracking()
                on registration.InvitationId equals invitation.Id
            where registration.Id == registrationId
            select new
            {
                registration.UserId, registration.InvitationId,
                invitation.CreatedByUserId, invitation.HouseholdId
            }).SingleOrDefaultAsync(cancellationToken);

        if (candidate is null || candidate.UserId == candidate.CreatedByUserId)
        {
            return false;
        }

        // Match enrollment's locking order, but do not require issuer permission
        // or a non-deleted household in order to remove an abandoned account.
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT 1 FROM "AspNetUsers" WHERE "Id" = {candidate.CreatedByUserId}
            FOR UPDATE
            """, cancellationToken);
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT 1 FROM households WHERE id = {candidate.HouseholdId}
            FOR UPDATE
            """, cancellationToken);
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT 1 FROM household_memberships
            WHERE household_id = {candidate.HouseholdId}
                AND user_id = {candidate.CreatedByUserId}
            FOR UPDATE
            """, cancellationToken);

        var invitations = await database.HouseholdInvitations.FromSqlInterpolated(
            $"""
            SELECT i.* FROM household_invitations AS i
            WHERE i.id = {candidate.InvitationId}
                AND i.household_id = {candidate.HouseholdId}
                AND i.created_by_user_id = {candidate.CreatedByUserId}
            FOR UPDATE OF i
            """).AsNoTracking().ToListAsync(cancellationToken);
        var lockedInvitation = invitations.SingleOrDefault();
        if (lockedInvitation is null)
        {
            return false;
        }

        var accounts = await database.Users.FromSqlInterpolated(
            $"""
            SELECT u.* FROM "AspNetUsers" AS u WHERE u."Id" = {candidate.UserId}
            FOR UPDATE OF u
            """).AsNoTracking().ToListAsync(cancellationToken);
        var user = accounts.SingleOrDefault();

        var registrations = await database.PendingRegistrations.FromSqlInterpolated(
            $"""
            SELECT r.* FROM pending_registrations AS r
            WHERE r.id = {registrationId}
                AND r.user_id = {candidate.UserId}
                AND r.invitation_id = {candidate.InvitationId}
            FOR UPDATE OF r
            """).AsNoTracking().ToListAsync(cancellationToken);
        var registrationRow = registrations.SingleOrDefault();
        var now = clock.GetUtcNow();

        if (registrationRow is null || registrationRow.CompletedAtUtc is not null
            || registrationRow.CreatedAtUtc > now
            || user is null || !user.IsRegistrationPending || user.PasswordHash is not null
            || (registrationRow.CancelledAtUtc is null
                && registrationRow.ExpiresAtUtc > now && lockedInvitation.ExpiresAtUtc > now
                && lockedInvitation.RevokedAtUtc is null))
        {
            return false;
        }

        // A pending account should never own application or Identity access.
        // Refuse to erase an inconsistent account rather than deleting its data.
        if (await database.HouseholdMemberships.AnyAsync(item => item.UserId == user.Id, cancellationToken)
            || await database.HouseholdInvitations.AnyAsync(item => item.CreatedByUserId == user.Id
                || item.AcceptedByUserId == user.Id || item.RevokedByUserId == user.Id, cancellationToken)
            || await database.UserRoles.AnyAsync(item => item.UserId == user.Id, cancellationToken)
            || await database.UserLogins.AnyAsync(item => item.UserId == user.Id, cancellationToken)
            || await database.UserClaims.AnyAsync(item => item.UserId == user.Id, cancellationToken))
        {
            return false;
        }

        // FK cascades remove only the user's pending registration, challenges,
        // Identity records and verification audit rows. Keep the invitation and
        // both account/destination rate-limit rows: retrying cannot reset budgets.
        var deleted = await database.Users.Where(item => item.Id == user.Id
            && item.IsRegistrationPending && item.PasswordHash == null)
            .ExecuteDeleteAsync(cancellationToken);

        if (deleted != 1)
        {
            return false;
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
