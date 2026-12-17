using System.Security.Cryptography;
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

        Assert.Contains(migrations, migration =>
            migration.EndsWith("_AddHouseholdInvitations"));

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

    private static HouseholdInvitation NewInvitation(
        Guid householdId, Guid createdByUserId)
    {
        var createdAt = DateTimeOffset.FromUnixTimeSeconds(
            DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        return new HouseholdInvitation
        {
            HouseholdId = householdId,
            CreatedByUserId = createdByUserId,
            NormalizedEmail = "RECIPIENT@EXAMPLE.TEST",
            TokenHash = Convert.ToHexString(
                SHA256.HashData(Guid.NewGuid().ToByteArray())),
            CreatedAtUtc = createdAt,
            ExpiresAtUtc = createdAt.AddHours(24)
        };
    }

    private static async Task AssertInvitationConstraintAsync(
        RootedHearthsDbContext context, string expectedSqlState)
    {
        var exception = await Assert.ThrowsAsync<DbUpdateException>(
            async () => await context.SaveChangesAsync());

        var postgres = Assert.IsType<PostgresException>(
            exception.InnerException);

        Assert.Equal(expectedSqlState, postgres.SqlState);
    }

    [Theory]
    [InlineData("RECIPIENT@EXAMPLE.TEST", null, 1)]
    [InlineData(null, "+15551234567", 168)]
    [InlineData("RECIPIENT@EXAMPLE.TEST", "+15551234567", 24)]
    public async Task HouseholdInvitations_SupportRecipientOptionsAndValidExpiry(
        string? email, string? phoneNumber, int expiryHours)
    {
        await using var context = await CreateContextAsync();
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var ids = await SeedMembershipAsync(context);
        var invitation = NewInvitation(ids.HouseholdId, ids.UserId);
        invitation.NormalizedEmail = email;
        invitation.PhoneNumber = phoneNumber;
        invitation.ExpiresAtUtc = invitation.CreatedAtUtc.AddHours(expiryHours);

        context.HouseholdInvitations.Add(invitation);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var stored = await context.HouseholdInvitations
            .SingleAsync(item => item.Id == invitation.Id);

        Assert.Equal(ids.HouseholdId, stored.HouseholdId);
        Assert.Equal(ids.UserId, stored.CreatedByUserId);
        Assert.Equal(email, stored.NormalizedEmail);
        Assert.Equal(phoneNumber, stored.PhoneNumber);
        Assert.Equal(invitation.TokenHash, stored.TokenHash);
        Assert.Equal(invitation.CreatedAtUtc, stored.CreatedAtUtc);
        Assert.Equal(invitation.ExpiresAtUtc, stored.ExpiresAtUtc);
        Assert.Null(stored.AcceptedAtUtc);
        Assert.Null(stored.AcceptedByUserId);
        Assert.Null(stored.RevokedAtUtc);
        Assert.Null(stored.RevokedByUserId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HouseholdInvitations_SupportValidTerminalStatus(
        bool accepted)
    {
        await using var context = await CreateContextAsync();
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var ids = await SeedMembershipAsync(context);
        var invitation = NewInvitation(ids.HouseholdId, ids.UserId);
        var actor = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            DisplayName = "Invitation Test Actor"
        };

        context.Users.Add(actor);
        if (accepted)
        {
            invitation.AcceptedAtUtc = invitation.CreatedAtUtc;
            invitation.AcceptedByUserId = actor.Id;
        }
        else
        {
            invitation.RevokedAtUtc = invitation.CreatedAtUtc;
            invitation.RevokedByUserId = actor.Id;
        }

        context.HouseholdInvitations.Add(invitation);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var stored = await context.HouseholdInvitations
            .SingleAsync(item => item.Id == invitation.Id);

        Assert.Equal(invitation.AcceptedAtUtc, stored.AcceptedAtUtc);
        Assert.Equal(invitation.AcceptedByUserId, stored.AcceptedByUserId);
        Assert.Equal(invitation.RevokedAtUtc, stored.RevokedAtUtc);
        Assert.Equal(invitation.RevokedByUserId, stored.RevokedByUserId);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", "+15551234567")]
    [InlineData(null, "15551234567")]
    [InlineData("RECIPIENT@EXAMPLE.TEST", "+1 5551234567")]
    [InlineData(null, "+015551234567")]
    public async Task HouseholdInvitations_InvalidRecipient_IsRejected(
        string? email, string? phoneNumber)
    {
        await using var context = await CreateContextAsync();
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var ids = await SeedMembershipAsync(context);
        var invitation = NewInvitation(ids.HouseholdId, ids.UserId);
        invitation.NormalizedEmail = email;
        invitation.PhoneNumber = phoneNumber;

        context.HouseholdInvitations.Add(invitation);
        await AssertInvitationConstraintAsync(
            context, PostgresErrorCodes.CheckViolation);
    }

    [Theory]
    [InlineData('A', 63)]
    [InlineData('a', 64)]
    [InlineData('G', 64)]
    public async Task HouseholdInvitations_InvalidTokenHash_IsRejected(
        char character, int length)
    {
        await using var context = await CreateContextAsync();
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var ids = await SeedMembershipAsync(context);
        var invitation = NewInvitation(ids.HouseholdId, ids.UserId);
        invitation.TokenHash = new string(character, length);

        context.HouseholdInvitations.Add(invitation);
        await AssertInvitationConstraintAsync(
            context, PostgresErrorCodes.CheckViolation);
    }

    [Theory]
    [InlineData(59)]
    [InlineData(10081)]
    public async Task HouseholdInvitations_InvalidExpiry_IsRejected(
        int expiryMinutes)
    {
        await using var context = await CreateContextAsync();
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var ids = await SeedMembershipAsync(context);
        var invitation = NewInvitation(ids.HouseholdId, ids.UserId);
        invitation.ExpiresAtUtc = invitation.CreatedAtUtc.AddMinutes(expiryMinutes);

        context.HouseholdInvitations.Add(invitation);
        await AssertInvitationConstraintAsync(
            context, PostgresErrorCodes.CheckViolation);
    }

    [Fact]
    public async Task HouseholdInvitations_DuplicateTokenHashesAreRejectedAcrossHouseholds()
    {
        await using var context = await CreateContextAsync();
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var firstIds = await SeedMembershipAsync(context);
        var secondIds = await SeedMembershipAsync(context);
        var first = NewInvitation(firstIds.HouseholdId, firstIds.UserId);
        var second = NewInvitation(secondIds.HouseholdId, secondIds.UserId);
        second.TokenHash = first.TokenHash;
        second.NormalizedEmail = "ANOTHER@EXAMPLE.TEST";

        context.HouseholdInvitations.Add(first);
        await context.SaveChangesAsync();
        context.HouseholdInvitations.Add(second);

        await AssertInvitationConstraintAsync(
            context, PostgresErrorCodes.UniqueViolation);
    }

    [Theory]
    [InlineData("accepted-time-only")]
    [InlineData("accepted-user-only")]
    [InlineData("revoked-time-only")]
    [InlineData("revoked-user-only")]
    [InlineData("accepted-and-revoked")]
    [InlineData("accepted-before-creation")]
    [InlineData("accepted-at-expiry")]
    [InlineData("revoked-before-creation")]
    public async Task HouseholdInvitations_InconsistentStatus_IsRejected(
        string invalidStatus)
    {
        await using var context = await CreateContextAsync();
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var ids = await SeedMembershipAsync(context);
        var invitation = NewInvitation(ids.HouseholdId, ids.UserId);

        switch (invalidStatus)
        {
            case "accepted-time-only":
                invitation.AcceptedAtUtc = invitation.CreatedAtUtc;
                break;
            case "accepted-user-only":
                invitation.AcceptedByUserId = ids.UserId;
                break;
            case "revoked-time-only":
                invitation.RevokedAtUtc = invitation.CreatedAtUtc;
                break;
            case "revoked-user-only":
                invitation.RevokedByUserId = ids.UserId;
                break;
            case "accepted-and-revoked":
                invitation.AcceptedAtUtc = invitation.CreatedAtUtc;
                invitation.AcceptedByUserId = ids.UserId;
                invitation.RevokedAtUtc = invitation.CreatedAtUtc;
                invitation.RevokedByUserId = ids.UserId;
                break;
            case "accepted-before-creation":
                invitation.AcceptedAtUtc = invitation.CreatedAtUtc.AddSeconds(-1);
                invitation.AcceptedByUserId = ids.UserId;
                break;
            case "accepted-at-expiry":
                invitation.AcceptedAtUtc = invitation.ExpiresAtUtc;
                invitation.AcceptedByUserId = ids.UserId;
                break;
            case "revoked-before-creation":
                invitation.RevokedAtUtc = invitation.CreatedAtUtc.AddSeconds(-1);
                invitation.RevokedByUserId = ids.UserId;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(invalidStatus));
        }

        context.HouseholdInvitations.Add(invitation);
        await AssertInvitationConstraintAsync(
            context, PostgresErrorCodes.CheckViolation);
    }

    [Theory]
    [InlineData("household")]
    [InlineData("creator")]
    [InlineData("accepted-user")]
    [InlineData("revoked-user")]
    public async Task HouseholdInvitations_InvalidForeignKeysAreRejected(
        string missingReference)
    {
        await using var context = await CreateContextAsync();
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var ids = await SeedMembershipAsync(context);
        var invitation = NewInvitation(ids.HouseholdId, ids.UserId);
        var missingId = Guid.NewGuid();

        switch (missingReference)
        {
            case "household":
                invitation.HouseholdId = missingId;
                break;
            case "creator":
                invitation.CreatedByUserId = missingId;
                break;
            case "accepted-user":
                invitation.AcceptedAtUtc = invitation.CreatedAtUtc;
                invitation.AcceptedByUserId = missingId;
                break;
            case "revoked-user":
                invitation.RevokedAtUtc = invitation.CreatedAtUtc;
                invitation.RevokedByUserId = missingId;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(missingReference));
        }

        context.HouseholdInvitations.Add(invitation);
        await AssertInvitationConstraintAsync(
            context, PostgresErrorCodes.ForeignKeyViolation);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HouseholdInvitations_DeletingReferencedTerminalActorIsRejected(
        bool accepted)
    {
        await using var context = await CreateContextAsync();
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var ids = await SeedMembershipAsync(context);
        var invitation = NewInvitation(ids.HouseholdId, ids.UserId);
        var actor = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            DisplayName = "Invitation Test Actor"
        };

        context.Users.Add(actor);
        if (accepted)
        {
            invitation.AcceptedAtUtc = invitation.CreatedAtUtc;
            invitation.AcceptedByUserId = actor.Id;
        }
        else
        {
            invitation.RevokedAtUtc = invitation.CreatedAtUtc;
            invitation.RevokedByUserId = actor.Id;
        }

        context.HouseholdInvitations.Add(invitation);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var exception = await Assert.ThrowsAsync<PostgresException>(
            async () => await context.Users
                .Where(user => user.Id == actor.Id)
                .ExecuteDeleteAsync());

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, exception.SqlState);
    }
}
