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
            FOR UPDATE OF h, m
            """,
            cancellationToken);

        var membership = await _database.HouseholdMemberships
            .Include(m => m.Household)
            .SingleOrDefaultAsync(m =>
                m.UserId == userId
                && m.HouseholdId == householdId
                && m.Status == MembershipStatus.Active,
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
    public async Task<IReadOnlyList<HouseholdSummary>> ListAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var memberships = await _database.HouseholdMemberships
            .AsNoTracking()
            .Where(membership =>
                membership.UserId == userId
                && membership.Status == MembershipStatus.Active)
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
                && membership.Status == MembershipStatus.Active)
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