using Microsoft.EntityFrameworkCore;
using Npgsql;
using RootedHearths.Api.Data;
using RootedHearths.Api.Households;
using RootedHearths.Api.Identity;
using Xunit;

namespace RootedHearths.Api.Tests;

[Collection("PostgreSQL integration")]
public class DatabaseIntegrationTests
{
    private static async Task<RootedHearthsDbContext>
        CreateContextAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable(
            "ROOTED_HEARTHS_TEST_CONNECTION");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Test database connection is not configured.");
        }

        var connection = new NpgsqlConnectionStringBuilder(
            connectionString);

        if (connection.Database != "rooted_hearths_test"
            || connection.Username != "rooted_hearths_test_app"
            || connection.Host is not
                ("localhost" or "127.0.0.1" or "::1"))
        {
            throw new InvalidOperationException(
                "Tests must use the isolated local test database.");
        }

        var options = new DbContextOptionsBuilder<
            RootedHearthsDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        var context = new RootedHearthsDbContext(options);

        try
        {
            await context.Database.MigrateAsync();
            return context;
        }
        catch
        {
            await context.DisposeAsync();
            throw;
        }
    }

    [Fact]
    public async Task DatabaseMigrations_ApplySuccessfully()
    {
        await using var context = await CreateContextAsync();

        Assert.True(await context.Database.CanConnectAsync());

        var migrations =
            await context.Database.GetAppliedMigrationsAsync();

        Assert.Contains(migrations, migration =>
            migration.EndsWith("_InitialIdentityAndHouseholds"));

        Assert.Empty(
            await context.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task HouseholdMemberships_SupportMultipleOwnersAndHouseholds()
    {
        await using var context = await CreateContextAsync();

        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var userOne = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            DisplayName = "Test User One"
        };

        var userTwo = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            DisplayName = "Test User Two"
        };

        var householdOne = new Household
        {
            Name = "Test Household One"
        };

        var householdTwo = new Household
        {
            Name = "Test Household Two"
        };

        context.Users.AddRange(userOne, userTwo);

        context.Households.AddRange(
            householdOne, householdTwo);

        context.HouseholdMemberships.AddRange(
            new HouseholdMembership
            {
                HouseholdId = householdOne.Id,
                UserId = userOne.Id,
                Role = HouseholdRole.Owner,
                Status = MembershipStatus.Active
            },
            new HouseholdMembership
            {
                HouseholdId = householdOne.Id,
                UserId = userTwo.Id,
                Role = HouseholdRole.Owner,
                Status = MembershipStatus.Active
            },
            new HouseholdMembership
            {
                HouseholdId = householdTwo.Id,
                UserId = userOne.Id,
                Role = HouseholdRole.Member,
                Status = MembershipStatus.Active
            });

        await context.SaveChangesAsync();

        var owners = await context.HouseholdMemberships
            .CountAsync(m =>
                m.HouseholdId == householdOne.Id
                && m.Role == HouseholdRole.Owner
                && m.Status == MembershipStatus.Active);

        var memberships = await context.HouseholdMemberships
            .CountAsync(m => m.UserId == userOne.Id);

        Assert.Equal(2, owners);
        Assert.Equal(2, memberships);

        await transaction.RollbackAsync();
    }
    private static async Task<(Guid HouseholdId, Guid UserId)>
    SeedMembershipAsync(RootedHearthsDbContext context)
{
    var user = new ApplicationUser
    {
        Id = Guid.NewGuid(),
        DisplayName = "Constraint Test User"
    };

    var household = new Household
    {
        Name = "Constraint Test Household"
    };

    context.Users.Add(user);
    context.Households.Add(household);

    context.HouseholdMemberships.Add(
        new HouseholdMembership
        {
            HouseholdId = household.Id,
            UserId = user.Id,
            Role = HouseholdRole.Owner,
            Status = MembershipStatus.Active
        });

    await context.SaveChangesAsync();

    return (household.Id, user.Id);
}

[Fact]
public async Task DuplicateMembership_IsRejected()
{
    await using var context = await CreateContextAsync();
    await using var transaction =
        await context.Database.BeginTransactionAsync();

    var ids = await SeedMembershipAsync(context);

    context.ChangeTracker.Clear();

    context.HouseholdMemberships.Add(
        new HouseholdMembership
        {
            HouseholdId = ids.HouseholdId,
            UserId = ids.UserId
        });

    var exception = await Assert.ThrowsAsync<DbUpdateException>(
        async () => await context.SaveChangesAsync());

    var postgres = Assert.IsType<PostgresException>(
        exception.InnerException);

    Assert.Equal(
        PostgresErrorCodes.UniqueViolation,
        postgres.SqlState);
}

[Theory]
[InlineData(true)]
[InlineData(false)]
public async Task InvalidMembershipValues_AreRejected(
    bool invalidRole)
{
    await using var context = await CreateContextAsync();
    await using var transaction =
        await context.Database.BeginTransactionAsync();

    var ids = await SeedMembershipAsync(context);

    var membership = await context.HouseholdMemberships
        .SingleAsync(m =>
            m.HouseholdId == ids.HouseholdId
            && m.UserId == ids.UserId);

    if (invalidRole)
    {
        membership.Role = (HouseholdRole)999;
    }
    else
    {
        membership.Status = (MembershipStatus)999;
    }

    var exception = await Assert.ThrowsAsync<DbUpdateException>(
        async () => await context.SaveChangesAsync());

    var postgres = Assert.IsType<PostgresException>(
        exception.InnerException);

    Assert.Equal(
        PostgresErrorCodes.CheckViolation,
        postgres.SqlState);
}

[Theory]
[InlineData(true)]
[InlineData(false)]
public async Task InvalidForeignKeys_AreRejected(
    bool missingUser)
{
    await using var context = await CreateContextAsync();
    await using var transaction =
        await context.Database.BeginTransactionAsync();

    var ids = await SeedMembershipAsync(context);

    context.HouseholdMemberships.Add(
        new HouseholdMembership
        {
            HouseholdId = missingUser
                ? ids.HouseholdId : Guid.NewGuid(),

            UserId = missingUser
                ? Guid.NewGuid() : ids.UserId
        });

    var exception = await Assert.ThrowsAsync<DbUpdateException>(
        async () => await context.SaveChangesAsync());

    var postgres = Assert.IsType<PostgresException>(
        exception.InnerException);

    Assert.Equal(
        PostgresErrorCodes.ForeignKeyViolation,
        postgres.SqlState);
}

[Theory]
[InlineData(true)]
[InlineData(false)]
public async Task DeletingReferencedRecords_IsRejected(
    bool deleteUser)
{
    await using var context = await CreateContextAsync();
    await using var transaction =
        await context.Database.BeginTransactionAsync();

    var ids = await SeedMembershipAsync(context);

    context.ChangeTracker.Clear();

    var exception = await Assert.ThrowsAsync<PostgresException>(
        async () =>
        {
            if (deleteUser)
            {
                await context.Users
                    .Where(u => u.Id == ids.UserId)
                    .ExecuteDeleteAsync();
            }
            else
            {
                await context.Households
                    .Where(h => h.Id == ids.HouseholdId)
                    .ExecuteDeleteAsync();
            }
        });

    Assert.Equal(
        PostgresErrorCodes.ForeignKeyViolation,
        exception.SqlState);
    }
}