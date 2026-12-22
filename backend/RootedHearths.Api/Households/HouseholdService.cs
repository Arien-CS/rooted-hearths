using Microsoft.EntityFrameworkCore;
using RootedHearths.Api.Data;

namespace RootedHearths.Api.Households;

public class HouseholdService
{
    private readonly RootedHearthsDbContext _database;

    public HouseholdService(
        RootedHearthsDbContext database)
    {
        _database = database;
    }

    public async Task<HouseholdSummary?> CreateAsync(
    Guid userId,
    string name,
    CancellationToken cancellationToken = default)
{
    name = name.Trim();

    if (userId == Guid.Empty
        || name.Length == 0
        || name.Length > 120)
    {
        throw new ArgumentException(
            "Invalid household information.");
    }

    await using var transaction =
        await _database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted,
            cancellationToken);

    await _database.Database.ExecuteSqlInterpolatedAsync(
        $"""
        SELECT 1 FROM "AspNetUsers"
        WHERE "Id" = {userId}
        FOR UPDATE
        """,
        cancellationToken);

    var pattern = name
        .Replace("\\", "\\\\")
        .Replace("%", "\\%")
        .Replace("_", "\\_");

    var duplicateExists = await _database.HouseholdMemberships
        .AnyAsync(membership =>
            membership.UserId == userId
            && membership.Status == MembershipStatus.Active
            && membership.Household.DeletedAtUtc == null
            && EF.Functions.ILike(
                membership.Household.Name,
                pattern,
                "\\"),
            cancellationToken);

    if (duplicateExists)
    {
        return null;
    }

    var household = new Household
    {
        Name = name
    };

    var membership = new HouseholdMembership
    {
        HouseholdId = household.Id,
        UserId = userId,
        Role = HouseholdRole.Owner,
        Status = MembershipStatus.Active
    };

    _database.Households.Add(household);
    _database.HouseholdMemberships.Add(membership);

    await _database.SaveChangesAsync(cancellationToken);

    await transaction.CommitAsync(cancellationToken);

    return new HouseholdSummary(
        household.Id,
        household.Name,
        membership.Role.ToString());
}

    public async Task<(HouseholdRenameStatus Status, HouseholdSummary? Household)>
        RenameAsync(
            Guid userId,
            Guid householdId,
            string name,
            CancellationToken cancellationToken = default)
    {
        name = name.Trim();

        if (userId == Guid.Empty
            || householdId == Guid.Empty
            || name.Length == 0
            || name.Length > 120)
        {
            throw new ArgumentException(
                "Invalid household information.");
        }

        await using var transaction =
            await _database.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.ReadCommitted,
                cancellationToken);

        // Coordinate with household creation and other renames.
        await _database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT 1 FROM "AspNetUsers"
            WHERE "Id" = {userId}
            FOR UPDATE
            """,
            cancellationToken);

        // Lock the household and the user's active membership.
        await _database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT 1
            FROM household_memberships AS m
            INNER JOIN households AS h
                ON m.household_id = h.id
            WHERE m.user_id = {userId}
                AND m.household_id = {householdId}
                AND m.status = 'Active'
                AND h.deleted_at_utc IS NULL
            FOR UPDATE OF h, m
            """,
            cancellationToken);

        var membership = await _database.HouseholdMemberships
            .Include(m => m.Household)
            .SingleOrDefaultAsync(m =>
                m.UserId == userId
                && m.HouseholdId == householdId
                && m.Status == MembershipStatus.Active
                && m.Household.DeletedAtUtc == null,
                cancellationToken);

        if (membership is null)
        {
            return (HouseholdRenameStatus.NotFound, null);
        }

        if (membership.Role != HouseholdRole.Owner
            && membership.Role != HouseholdRole.Administrator)
        {
            return (HouseholdRenameStatus.Forbidden, null);
        }

        var pattern = name
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_");

        var duplicateExists = await _database.HouseholdMemberships
            .AnyAsync(m =>
                m.UserId == userId
                && m.HouseholdId != householdId
                && m.Status == MembershipStatus.Active
                && m.Household.DeletedAtUtc == null
                && EF.Functions.ILike(
                    m.Household.Name,
                    pattern,
                    "\\"),
                cancellationToken);

        if (duplicateExists)
        {
            return (HouseholdRenameStatus.DuplicateName, null);
        }

        membership.Household.Name = name;

        await _database.SaveChangesAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return (
            HouseholdRenameStatus.Success,
            new HouseholdSummary(
                householdId,
                membership.Household.Name,
                membership.Role.ToString())
        );
    }
    public async Task<HouseholdDeleteStatus> DeleteAsync(
        Guid userId,
        Guid householdId,
        string confirmationName,
        CancellationToken cancellationToken = default)
    {
        await using var transaction =
            await _database.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.ReadCommitted,
                cancellationToken);

        // Use the same lock order as creation and renaming.
        await _database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT 1 FROM "AspNetUsers"
            WHERE "Id" = {userId}
            FOR UPDATE
            """,
            cancellationToken);

        await _database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT 1
            FROM household_memberships AS m
            INNER JOIN households AS h
                ON m.household_id = h.id
            WHERE m.user_id = {userId}
                AND m.household_id = {householdId}
                AND m.status = 'Active'
                AND h.deleted_at_utc IS NULL
            FOR UPDATE OF h, m
            """,
            cancellationToken);

        var membership = await _database.HouseholdMemberships
            .Include(m => m.Household)
            .SingleOrDefaultAsync(m =>
                m.UserId == userId
                && m.HouseholdId == householdId
                && m.Status == MembershipStatus.Active
                && m.Household.DeletedAtUtc == null,
                cancellationToken);

        if (membership is null)
        {
            return HouseholdDeleteStatus.NotFound;
        }

        if (membership.Role != HouseholdRole.Owner)
        {
            return HouseholdDeleteStatus.Forbidden;
        }

        if (!string.Equals(
            confirmationName,
            membership.Household.Name,
            StringComparison.Ordinal))
        {
            return HouseholdDeleteStatus.ConfirmationMismatch;
        }

        membership.Household.DeletedAtUtc = DateTimeOffset.UtcNow;
        membership.Household.DeletedByUserId = userId;

        await _database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return HouseholdDeleteStatus.Success;
    }

    private const int RestoreWindowDays = 30;

    public async Task<IReadOnlyList<DeletedHouseholdSummary>> ListDeletedAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-RestoreWindowDays);

        var deleted = await _database.HouseholdMemberships
            .AsNoTracking()
            .Where(m =>
                m.UserId == userId
                && m.Status == MembershipStatus.Active
                && m.Role == HouseholdRole.Owner
                && m.Household.DeletedAtUtc > cutoff)
            .OrderByDescending(m => m.Household.DeletedAtUtc)
            .ThenBy(m => m.HouseholdId)
            .Select(m => new
            {
                Id = m.HouseholdId,
                m.Household.Name,
                DeletedAtUtc = m.Household.DeletedAtUtc!.Value
            })
            .ToListAsync(cancellationToken);

        return deleted.Select(h => new DeletedHouseholdSummary(
            h.Id,
            h.Name,
            h.DeletedAtUtc,
            h.DeletedAtUtc.AddDays(RestoreWindowDays)))
            .ToList();
    }

    public async Task<(HouseholdRestoreStatus Status, HouseholdSummary? Household)>
        RestoreAsync(
            Guid userId,
            Guid householdId,
            CancellationToken cancellationToken = default)
    {
        await using var transaction =
            await _database.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.ReadCommitted,
                cancellationToken);

        // Coordinate with creation, renaming and deletion.
        await _database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT 1 FROM "AspNetUsers"
            WHERE "Id" = {userId}
            FOR UPDATE
            """,
            cancellationToken);

        await _database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT 1
            FROM household_memberships AS m
            INNER JOIN households AS h
                ON m.household_id = h.id
            WHERE m.user_id = {userId}
                AND m.household_id = {householdId}
                AND m.status = 'Active'
                AND h.deleted_at_utc IS NOT NULL
            FOR UPDATE OF h, m
            """,
            cancellationToken);

        var membership = await _database.HouseholdMemberships
            .Include(m => m.Household)
            .SingleOrDefaultAsync(m =>
                m.UserId == userId
                && m.HouseholdId == householdId
                && m.Status == MembershipStatus.Active
                && m.Household.DeletedAtUtc != null,
                cancellationToken);

        if (membership is null)
        {
            return (HouseholdRestoreStatus.NotFound, null);
        }

        if (membership.Role != HouseholdRole.Owner)
        {
            return (HouseholdRestoreStatus.Forbidden, null);
        }

        var household = membership.Household;

        if (household.DeletedAtUtc <=
            DateTimeOffset.UtcNow.AddDays(-RestoreWindowDays))
        {
            return (HouseholdRestoreStatus.Expired, null);
        }

        var pattern = household.Name
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_");

        var duplicate = await _database.HouseholdMemberships
            .AnyAsync(m =>
                m.UserId == userId
                && m.HouseholdId != householdId
                && m.Status == MembershipStatus.Active
                && m.Household.DeletedAtUtc == null
                && EF.Functions.ILike(
                    m.Household.Name, pattern, "\\"),
                cancellationToken);

        if (duplicate)
        {
            return (HouseholdRestoreStatus.DuplicateName, null);
        }

        household.DeletedAtUtc = null;
        household.DeletedByUserId = null;

        await _database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return (HouseholdRestoreStatus.Success,
            new HouseholdSummary(household.Id, household.Name,
                membership.Role.ToString()));
    }

    public async Task<IReadOnlyList<HouseholdSummary>> ListAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var memberships = await _database.HouseholdMemberships
            .AsNoTracking()
            .Where(membership =>
                membership.UserId == userId
                && membership.Status == MembershipStatus.Active
                && membership.Household.DeletedAtUtc == null)
            .OrderBy(membership => membership.Household.Name)
            .ThenBy(membership => membership.HouseholdId)
            .Select(membership => new
            {
                Id = membership.HouseholdId,
                Name = membership.Household.Name,
                membership.Role
            })
            .ToListAsync(cancellationToken);

        return memberships
            .Select(membership => new HouseholdSummary(
                membership.Id,
                membership.Name,
                membership.Role.ToString()))
            .ToList();
    }

    public async Task<HouseholdRoleChangeStatus> ChangeMemberRoleAsync(
        Guid actorId, Guid householdId, Guid targetId,
        HouseholdRole expectedRole, HouseholdRole newRole,
        CancellationToken cancellationToken = default)
    {
        if (actorId == Guid.Empty || householdId == Guid.Empty || targetId == Guid.Empty
            || expectedRole is not (HouseholdRole.Member or HouseholdRole.Administrator)
            || newRole is not (HouseholdRole.Member or HouseholdRole.Administrator)
            || expectedRole == newRole)
        {
            return HouseholdRoleChangeStatus.InvalidInput;
        }

        // Preliminary access check avoids taking locks for unrelated accounts.
        // This is not the authorization decision for the mutation.
        var access = await GetAsync(actorId, householdId, cancellationToken);
        if (access is null)
            return HouseholdRoleChangeStatus.NotFound;
        if (access.Role != nameof(HouseholdRole.Owner) || actorId == targetId)
            return HouseholdRoleChangeStatus.Forbidden;
        if (!await _database.HouseholdMemberships.AnyAsync(member =>
            member.HouseholdId == householdId && member.UserId == targetId
            && member.Status == MembershipStatus.Active && !member.User.IsRegistrationPending,
            cancellationToken))
            return HouseholdRoleChangeStatus.NotFound;

        await using var transaction = await _database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, cancellationToken);

        // Match invitation acceptance: acquire both account locks in database
        // UUID order before the shared household/membership locks.
        var accounts = await _database.Users.FromSqlInterpolated(
            $"""
            SELECT u.* FROM "AspNetUsers" AS u
            WHERE u."Id" = {actorId} OR u."Id" = {targetId}
            ORDER BY u."Id"
            FOR UPDATE OF u
            """).AsNoTracking().ToListAsync(cancellationToken);
        if (accounts.Count != 2 || accounts.Any(account => account.IsRegistrationPending))
            return HouseholdRoleChangeStatus.NotFound;

        // Authorize against the locked rows themselves, not an unlocked
        // follow-up read or the role sent by the browser.
        var memberships = await _database.HouseholdMemberships.FromSqlInterpolated(
            $"""
            SELECT m.* FROM household_memberships AS m
            INNER JOIN households AS h ON h.id = m.household_id
            WHERE m.household_id = {householdId}
                AND (m.user_id = {actorId} OR m.user_id = {targetId})
                AND m.status = 'Active' AND h.deleted_at_utc IS NULL
            ORDER BY m.user_id
            FOR UPDATE OF h, m
            """).AsTracking().ToListAsync(cancellationToken);

        var actor = memberships.SingleOrDefault(member => member.UserId == actorId);
        if (actor is null)
            return HouseholdRoleChangeStatus.NotFound;
        if (actor.Role != HouseholdRole.Owner)
            return HouseholdRoleChangeStatus.Forbidden;

        var target = memberships.SingleOrDefault(member => member.UserId == targetId);
        if (target is null)
            return HouseholdRoleChangeStatus.NotFound;
        if (target.Role == HouseholdRole.Owner)
            return HouseholdRoleChangeStatus.Forbidden;
        if (target.Role != expectedRole)
            return HouseholdRoleChangeStatus.Conflict;

        // Only the membership role changes; no Owner row can be modified here.
        target.Role = newRole;
        await _database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return HouseholdRoleChangeStatus.Success;
    }

    public async Task<HouseholdMemberRemovalStatus> RemoveMemberAsync(
        Guid actorId, Guid householdId, Guid targetId, HouseholdRole expectedRole,
        CancellationToken cancellationToken = default)
    {
        if (actorId == Guid.Empty || householdId == Guid.Empty || targetId == Guid.Empty
            || expectedRole is not (HouseholdRole.Member or HouseholdRole.Administrator))
            return HouseholdMemberRemovalStatus.InvalidInput;

        var access = await GetAsync(actorId, householdId, cancellationToken);
        if (access is null)
            return HouseholdMemberRemovalStatus.NotFound;
        if (access.Role is not (nameof(HouseholdRole.Owner) or nameof(HouseholdRole.Administrator))
            || actorId == targetId)
            return HouseholdMemberRemovalStatus.Forbidden;

        if (!await _database.HouseholdMemberships.AnyAsync(member =>
            member.HouseholdId == householdId && member.UserId == targetId
            && member.Status == MembershipStatus.Active && !member.User.IsRegistrationPending,
            cancellationToken))
            return HouseholdMemberRemovalStatus.NotFound;

        await using var transaction = await _database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, cancellationToken);

        // Same ordering as role changes and invitation acceptance.
        var accounts = await _database.Users.FromSqlInterpolated(
            $"""
            SELECT u.* FROM "AspNetUsers" AS u
            WHERE u."Id" = {actorId} OR u."Id" = {targetId}
            ORDER BY u."Id"
            FOR UPDATE OF u
            """).AsNoTracking().ToListAsync(cancellationToken);
        if (accounts.Count != 2 || accounts.Any(account => account.IsRegistrationPending))
            return HouseholdMemberRemovalStatus.NotFound;

        var memberships = await _database.HouseholdMemberships.FromSqlInterpolated(
            $"""
            SELECT m.* FROM household_memberships AS m
            INNER JOIN households AS h ON h.id = m.household_id
            WHERE m.household_id = {householdId}
                AND (m.user_id = {actorId} OR m.user_id = {targetId})
                AND m.status = 'Active' AND h.deleted_at_utc IS NULL
            ORDER BY m.user_id
            FOR UPDATE OF h, m
            """).AsTracking().ToListAsync(cancellationToken);

        var actor = memberships.SingleOrDefault(member => member.UserId == actorId);
        if (actor is null)
            return HouseholdMemberRemovalStatus.NotFound;
        if (actor.Role is not (HouseholdRole.Owner or HouseholdRole.Administrator))
            return HouseholdMemberRemovalStatus.Forbidden;

        var target = memberships.SingleOrDefault(member => member.UserId == targetId);
        if (target is null)
            return HouseholdMemberRemovalStatus.NotFound;
        if (target.Role is not (HouseholdRole.Member or HouseholdRole.Administrator)
            || (actor.Role == HouseholdRole.Administrator && target.Role != HouseholdRole.Member))
            return HouseholdMemberRemovalStatus.Forbidden;
        if (target.Role != expectedRole)
            return HouseholdMemberRemovalStatus.Conflict;

        // Do not delete the account, role, joined timestamp or membership row.
        // The existing active-membership checks deny access immediately after commit.
        target.Status = MembershipStatus.Revoked;
        _database.HouseholdMemberRemovalEvents.Add(new HouseholdMemberRemovalEvent
        {
            HouseholdId = householdId,
            ActorUserId = actorId,
            TargetUserId = targetId,
            PreviousRole = target.Role,
            OccurredAtUtc = DateTimeOffset.UtcNow
        });
        await _database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return HouseholdMemberRemovalStatus.Success;
    }

    public async Task<HouseholdDepartureStatus> LeaveAsync(
        Guid userId, Guid householdId, HouseholdRole expectedRole,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty || householdId == Guid.Empty
            || expectedRole is not (HouseholdRole.Member or HouseholdRole.Administrator or HouseholdRole.Owner))
            return HouseholdDepartureStatus.InvalidInput;

        // Avoid locking household rows for callers without an active membership.
        if (await GetAsync(userId, householdId, cancellationToken) is null)
            return HouseholdDepartureStatus.NotFound;

        await using var transaction = await _database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, cancellationToken);

        // Follow the account -> household/membership lock order used by removals
        // and role changes. Two departing owners must serialize on the household.
        var accounts = await _database.Users.FromSqlInterpolated(
            $"""
            SELECT u.* FROM "AspNetUsers" AS u
            WHERE u."Id" = {userId}
            FOR UPDATE OF u
            """).AsNoTracking().ToListAsync(cancellationToken);
        var account = accounts.SingleOrDefault();
        if (account is null || account.IsRegistrationPending)
            return HouseholdDepartureStatus.NotFound;

        var memberships = await _database.HouseholdMemberships.FromSqlInterpolated(
            $"""
            SELECT m.* FROM household_memberships AS m
            INNER JOIN households AS h ON h.id = m.household_id
            WHERE m.household_id = {householdId} AND m.user_id = {userId}
                AND m.status = 'Active' AND h.deleted_at_utc IS NULL
            FOR UPDATE OF h, m
            """).AsTracking().ToListAsync(cancellationToken);

        var membership = memberships.SingleOrDefault();
        if (membership is null)
            return HouseholdDepartureStatus.NotFound;
        if (membership.Role != expectedRole)
            return HouseholdDepartureStatus.Conflict;

        // This is a fresh statement AFTER acquiring the household lock.
        // A second concurrent owner departure must see the first committed
        // revocation. Inactive, revoked and pending owners cannot satisfy it.
        if (membership.Role == HouseholdRole.Owner
            && !await _database.HouseholdMemberships.AnyAsync(other =>
                other.HouseholdId == householdId && other.UserId != userId
                && other.Status == MembershipStatus.Active
                && other.Role == HouseholdRole.Owner && !other.User.IsRegistrationPending,
                cancellationToken))
            return HouseholdDepartureStatus.LastOwner;

        membership.Status = MembershipStatus.Revoked;
        _database.HouseholdMemberRemovalEvents.Add(new HouseholdMemberRemovalEvent
        {
            HouseholdId = householdId,
            ActorUserId = userId,
            TargetUserId = userId,
            PreviousRole = membership.Role,
            OccurredAtUtc = DateTimeOffset.UtcNow
        });
        await _database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return HouseholdDepartureStatus.Success;
    }

    public async Task<IReadOnlyList<HouseholdMemberSummary>?> ListMembersAsync(
        Guid userId,
        Guid householdId,
        CancellationToken cancellationToken = default)
    {
        // Authorize the caller in the same database statement as the directory
        // read. Do not check access separately and then fetch unrestricted rows.
        var members = await _database.HouseholdMemberships
            .AsNoTracking()
            .Where(member =>
                member.HouseholdId == householdId
                && member.Status == MembershipStatus.Active
                && member.Household.DeletedAtUtc == null
                && !member.User.IsRegistrationPending
                && _database.HouseholdMemberships.Any(caller =>
                    caller.HouseholdId == member.HouseholdId
                    && caller.UserId == userId
                    && caller.Status == MembershipStatus.Active
                    && !caller.User.IsRegistrationPending))
            .OrderBy(member => member.User.DisplayName)
            .ThenBy(member => member.UserId)
            .Select(member => new
            {
                member.UserId,
                member.User.DisplayName,
                member.Role,
                member.JoinedAtUtc
            })
            .ToListAsync(cancellationToken);

        // An authorized caller is always included in their own directory.
        // Empty results therefore also conceal missing or inaccessible households.
        return members.Count == 0 ? null : members.Select(member =>
            new HouseholdMemberSummary(member.UserId, member.DisplayName,
                member.Role.ToString(), member.JoinedAtUtc, member.UserId == userId))
            .ToList();
    }

    public async Task<HouseholdSummary?> GetAsync(
        Guid userId,
        Guid householdId,
        CancellationToken cancellationToken = default)
    {
        var membership = await _database.HouseholdMemberships
            .AsNoTracking()
            .Where(membership =>
                membership.UserId == userId
                && membership.HouseholdId == householdId
                && membership.Status == MembershipStatus.Active
                && membership.Household.DeletedAtUtc == null)
            .Select(membership => new
            {
                Id = membership.HouseholdId,
                Name = membership.Household.Name,
                membership.Role
            })
            .SingleOrDefaultAsync(cancellationToken);

        return membership is null
            ? null
            : new HouseholdSummary(
                membership.Id,
                membership.Name,
                membership.Role.ToString());
    }
}

public record HouseholdMemberSummary(
    Guid UserId,
    string DisplayName,
    string Role,
    DateTimeOffset JoinedAtUtc,
    bool IsCurrentUser);

public record HouseholdSummary(
    Guid Id,
    string Name,
    string Role);

public enum HouseholdRenameStatus
{
    Success,
    NotFound,
    Forbidden,
    DuplicateName
}

public enum HouseholdDeleteStatus
{
    Success,
    NotFound,
    Forbidden,
    ConfirmationMismatch
}

public record DeletedHouseholdSummary(
    Guid Id,
    string Name,
    DateTimeOffset DeletedAtUtc,
    DateTimeOffset RestoreUntilUtc);

public enum HouseholdRestoreStatus
{
    Success,
    NotFound,
    Forbidden,
    Expired,
    DuplicateName
}

public enum HouseholdRoleChangeStatus
{
    Success,
    NotFound,
    Forbidden,
    InvalidInput,
    Conflict
}

public enum HouseholdMemberRemovalStatus
{
    Success,
    NotFound,
    Forbidden,
    InvalidInput,
    Conflict
}

public enum HouseholdDepartureStatus
{
    Success,
    NotFound,
    InvalidInput,
    Conflict,
    LastOwner
}
