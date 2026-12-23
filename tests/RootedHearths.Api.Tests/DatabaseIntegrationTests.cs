using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RootedHearths.Api.Calendar;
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

        Assert.Contains(migrations, migration =>
            migration.EndsWith("_AddContactVerificationChallenges"));

        Assert.Contains(migrations, migration =>
            migration.EndsWith("_AddContactVerificationSafeguards"));

        Assert.Contains(migrations, migration =>
            migration.EndsWith("_AddInvitationRegistration"));

        Assert.Contains(migrations, migration =>
            migration.EndsWith("_AddCalendarEvents"));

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

    private static ContactVerificationChallenge NewContactChallenge(
        Guid userId, ContactVerificationChannel channel)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(
            DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        return new ContactVerificationChallenge
        {
            UserId = userId,
            Channel = channel,
            Destination = channel == ContactVerificationChannel.Email
                ? "RECIPIENT@EXAMPLE.TEST" : "+15551234567",
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(
                channel == ContactVerificationChannel.Email
                    ? ContactVerificationChallenge.EmailLifetimeMinutes
                    : ContactVerificationChallenge.PhoneLifetimeMinutes)
        };
    }

    private static async Task<Guid> SeedContactUserAsync(
        RootedHearthsDbContext context)
    {
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            DisplayName = "Challenge Test User"
        };

        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user.Id;
    }

    [Fact]
    public async Task ContactChallenges_SupportOneRecordForEachChannel()
    {
        await using var context = await CreateContextAsync();
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var userId = await SeedContactUserAsync(context);
        var email = NewContactChallenge(userId, ContactVerificationChannel.Email);
        var phone = NewContactChallenge(userId, ContactVerificationChannel.Phone);

        context.ContactVerificationChallenges.AddRange(email, phone);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var stored = await context.ContactVerificationChallenges
            .Where(item => item.UserId == userId)
            .ToListAsync();

        Assert.Equal(2, stored.Count);
        foreach (var challenge in new[] { email, phone })
        {
            var record = Assert.Single(stored, row => row.Id == challenge.Id);
            Assert.Equal(challenge.Channel, record.Channel);
            Assert.Equal(challenge.Destination, record.Destination);
            Assert.Equal(challenge.CreatedAtUtc, record.CreatedAtUtc);
            Assert.Equal(challenge.ExpiresAtUtc, record.ExpiresAtUtc);
            Assert.Equal(0, record.FailedAttempts);
            Assert.Null(record.ConsumedAtUtc);
            Assert.Null(record.RevokedAtUtc);
        }

        var account = await context.Users.SingleAsync(user => user.Id == userId);
        Assert.False(account.EmailConfirmed);
        Assert.False(account.PhoneNumberConfirmed);
    }

    [Theory]
    [InlineData(ContactVerificationChannel.Email)]
    [InlineData(ContactVerificationChannel.Phone)]
    public async Task ContactChallenges_RejectDuplicateAccountChannel(
        ContactVerificationChannel channel)
    {
        await using var context = await CreateContextAsync();
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var userId = await SeedContactUserAsync(context);
        context.ContactVerificationChallenges.Add(NewContactChallenge(userId, channel));
        await context.SaveChangesAsync();

        context.ContactVerificationChallenges.Add(NewContactChallenge(userId, channel));
        await AssertInvitationConstraintAsync(
            context, PostgresErrorCodes.UniqueViolation);
    }

    [Theory]
    [InlineData("consumed")]
    [InlineData("revoked")]
    [InlineData("exhausted")]
    public async Task ContactChallenges_PersistTerminalAndAttemptStates(string state)
    {
        await using var context = await CreateContextAsync();
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var userId = await SeedContactUserAsync(context);
        var challenge = NewContactChallenge(userId, ContactVerificationChannel.Phone);

        switch (state)
        {
            case "consumed":
                challenge.FailedAttempts = 4;
                challenge.ConsumedAtUtc = challenge.CreatedAtUtc.AddMinutes(1);
                break;
            case "revoked":
                challenge.RevokedAtUtc = challenge.ExpiresAtUtc.AddMinutes(1);
                break;
            case "exhausted":
                challenge.FailedAttempts = ContactVerificationChallenge.MaximumFailedAttempts;
                break;
        }

        context.ContactVerificationChallenges.Add(challenge);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var record = await context.ContactVerificationChallenges
            .SingleAsync(item => item.Id == challenge.Id);
        Assert.Equal(challenge.FailedAttempts, record.FailedAttempts);
        Assert.Equal(challenge.ConsumedAtUtc, record.ConsumedAtUtc);
        Assert.Equal(challenge.RevokedAtUtc, record.RevokedAtUtc);
    }

    [Theory]
    [InlineData("unknown-channel")]
    [InlineData("blank-email")]
    [InlineData("bad-phone")]
    [InlineData("email-expiry-too-short")]
    [InlineData("email-expiry-too-long")]
    [InlineData("phone-expiry-too-long")]
    [InlineData("phone-expiry-too-short")]
    [InlineData("negative-attempts")]
    [InlineData("too-many-attempts")]
    [InlineData("consumed-before-creation")]
    [InlineData("consumed-at-expiration")]
    [InlineData("consumed-after-exhaustion")]
    [InlineData("consumed-and-revoked")]
    [InlineData("revoked-before-creation")]
    public async Task ContactChallenges_RejectInvalidState(string invalidState)
    {
        await using var context = await CreateContextAsync();
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var userId = await SeedContactUserAsync(context);
        var channel = invalidState.StartsWith("phone-", StringComparison.Ordinal)
            || invalidState == "bad-phone"
            ? ContactVerificationChannel.Phone : ContactVerificationChannel.Email;
        var challenge = NewContactChallenge(userId, channel);

        switch (invalidState)
        {
            case "unknown-channel": challenge.Channel = (ContactVerificationChannel)99; break;
            case "blank-email": challenge.Destination = "   "; break;
            case "bad-phone": challenge.Destination = "+1 555 123 4567"; break;
            case "email-expiry-too-short": challenge.ExpiresAtUtc = challenge.CreatedAtUtc.AddMinutes(29); break;
            case "email-expiry-too-long": challenge.ExpiresAtUtc = challenge.CreatedAtUtc.AddMinutes(31); break;
            case "phone-expiry-too-long": challenge.ExpiresAtUtc = challenge.CreatedAtUtc.AddMinutes(6); break;
            case "phone-expiry-too-short": challenge.ExpiresAtUtc = challenge.CreatedAtUtc.AddMinutes(4); break;
            case "negative-attempts": challenge.FailedAttempts = -1; break;
            case "too-many-attempts": challenge.FailedAttempts = 6; break;
            case "consumed-before-creation": challenge.ConsumedAtUtc = challenge.CreatedAtUtc.AddSeconds(-1); break;
            case "consumed-at-expiration": challenge.ConsumedAtUtc = challenge.ExpiresAtUtc; break;
            case "consumed-after-exhaustion":
                challenge.FailedAttempts = 5;
                challenge.ConsumedAtUtc = challenge.CreatedAtUtc.AddMinutes(1);
                break;
            case "consumed-and-revoked":
                challenge.ConsumedAtUtc = challenge.CreatedAtUtc.AddMinutes(1);
                challenge.RevokedAtUtc = challenge.CreatedAtUtc.AddMinutes(2);
                break;
            case "revoked-before-creation": challenge.RevokedAtUtc = challenge.CreatedAtUtc.AddSeconds(-1); break;
            default: throw new ArgumentOutOfRangeException(nameof(invalidState));
        }

        context.ContactVerificationChallenges.Add(challenge);
        await AssertInvitationConstraintAsync(
            context, PostgresErrorCodes.CheckViolation);
    }

    [Fact]
    public async Task ContactChallenges_RejectUnknownAccount()
    {
        await using var context = await CreateContextAsync();
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        context.ContactVerificationChallenges.Add(
            NewContactChallenge(Guid.NewGuid(), ContactVerificationChannel.Email));

        await AssertInvitationConstraintAsync(
            context, PostgresErrorCodes.ForeignKeyViolation);
    }

    [Fact]
    public async Task ContactChallenges_AreRemovedWithAccount()
    {
        await using var context = await CreateContextAsync();
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var userId = await SeedContactUserAsync(context);
        context.ContactVerificationChallenges.AddRange(
            NewContactChallenge(userId, ContactVerificationChannel.Email),
            NewContactChallenge(userId, ContactVerificationChannel.Phone));
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        await context.Users.Where(user => user.Id == userId).ExecuteDeleteAsync();

        Assert.False(await context.ContactVerificationChallenges
            .AnyAsync(item => item.UserId == userId));
    }

    private static ApplicationUser ContactClaimUser(
        string email, string phone, bool emailConfirmed, bool phoneConfirmed) => new()
    {
        Id = Guid.NewGuid(),
        DisplayName = "Contact Claim Test User",
        Email = email,
        NormalizedEmail = email.ToUpperInvariant(),
        PhoneNumber = phone,
        EmailConfirmed = emailConfirmed,
        PhoneNumberConfirmed = phoneConfirmed
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifiedContacts_RejectDuplicateConfirmedClaims(bool emailChannel)
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();

        var firstEmail = $"claim-{Guid.NewGuid():N}@example.test";
        var secondEmail = emailChannel ? firstEmail : $"claim-{Guid.NewGuid():N}@example.test";
        var firstPhone = "+15551234567";
        var secondPhone = emailChannel ? "+15551234568" : firstPhone;

        context.Users.Add(ContactClaimUser(
            firstEmail, firstPhone, emailChannel, !emailChannel));
        await context.SaveChangesAsync();

        context.Users.Add(ContactClaimUser(
            secondEmail, secondPhone, emailChannel, !emailChannel));

        await AssertInvitationConstraintAsync(context, PostgresErrorCodes.UniqueViolation);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifiedContacts_UnverifiedClaimDoesNotReserveContact(bool emailChannel)
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();

        var email = $"claim-{Guid.NewGuid():N}@example.test";
        var phone = "+15551234567";
        var unverified = ContactClaimUser(email, phone, false, false);
        var verified = ContactClaimUser(
            emailChannel ? email : $"claim-{Guid.NewGuid():N}@example.test",
            emailChannel ? "+15551234568" : phone,
            emailChannel, !emailChannel);

        context.Users.AddRange(unverified, verified);
        await context.SaveChangesAsync();

        // An unverified account cannot elevate its existing claim while
        // another account owns the verified value.
        if (emailChannel)
        {
            unverified.EmailConfirmed = true;
        }
        else
        {
            unverified.PhoneNumberConfirmed = true;
        }

        await AssertInvitationConstraintAsync(context, PostgresErrorCodes.UniqueViolation);
    }

    [Fact]
    public async Task VerifiedContacts_DistinctConfirmedContactsAreAllowed()
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();

        var first = ContactClaimUser($"claim-{Guid.NewGuid():N}@example.test", "+15551234567", true, true);
        var second = ContactClaimUser($"claim-{Guid.NewGuid():N}@example.test", "+15551234568", true, true);
        context.Users.AddRange(first, second);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var stored = await context.Users.Where(user => user.Id == first.Id || user.Id == second.Id)
            .ToListAsync();
        Assert.Equal(2, stored.Count);
        Assert.All(stored, user =>
        {
            Assert.True(user.EmailConfirmed);
            Assert.True(user.PhoneNumberConfirmed);
        });
    }

    [Theory]
    [InlineData(null, "RECIPIENT@EXAMPLE.TEST")]
    [InlineData("recipient@example.test", null)]
    [InlineData("   ", "RECIPIENT@EXAMPLE.TEST")]
    [InlineData("recipient@example.test", "   ")]
    public async Task VerifiedContacts_RejectMissingOrBlankConfirmedEmail(
        string? email, string? normalized)
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();

        var user = ContactClaimUser("recipient@example.test", "+15551234567", true, false);
        user.Email = email;
        user.NormalizedEmail = normalized;
        context.Users.Add(user);
        await AssertInvitationConstraintAsync(context, PostgresErrorCodes.CheckViolation);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("15551234567")]
    [InlineData("+1 555 123 4567")]
    [InlineData("+05551234567")]
    [InlineData("+1234567890123456")]
    public async Task VerifiedContacts_RejectMissingOrMalformedConfirmedPhone(string? phone)
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();

        var user = ContactClaimUser("recipient@example.test", "+15551234567", false, true);
        user.PhoneNumber = phone;
        context.Users.Add(user);
        await AssertInvitationConstraintAsync(context, PostgresErrorCodes.CheckViolation);
    }

    private static ApplicationUser PendingAccount()
    {
        var email = $"pending-{Guid.NewGuid():N}@example.test";
        return new ApplicationUser
        {
            Id = Guid.NewGuid(),
            DisplayName = "Pending Registration Test",
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            UserName = email,
            NormalizedUserName = email.ToUpperInvariant(),
            PhoneNumber = "+15551234567",
            IsRegistrationPending = true
        };
    }

    private static PendingRegistration NewRegistration(Guid userId, Guid invitationId)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return new PendingRegistration
        {
            UserId = userId,
            InvitationId = invitationId,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddHours(PendingRegistration.LifetimeHours),
            SessionTokenHash = Convert.ToHexString(SHA256.HashData(Guid.NewGuid().ToByteArray()))
        };
    }

    private static async Task<PendingRegistration> SeedRegistrationAsync(RootedHearthsDbContext context)
    {
        var owner = await SeedMembershipAsync(context);
        var invitation = NewInvitation(owner.HouseholdId, owner.UserId);
        var pending = PendingAccount();

        context.Users.Add(pending);
        context.HouseholdInvitations.Add(invitation);
        await context.SaveChangesAsync();

        return NewRegistration(pending.Id, invitation.Id);
    }

    [Fact]
    public async Task PendingRegistration_PersistsPasswordlessAccountAndSessionDigest()
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var registration = await SeedRegistrationAsync(context);

        context.PendingRegistrations.Add(registration);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var stored = await context.PendingRegistrations.SingleAsync(item => item.Id == registration.Id);
        var user = await context.Users.SingleAsync(item => item.Id == registration.UserId);
        Assert.True(user.IsRegistrationPending);
        Assert.Null(user.PasswordHash);
        Assert.False(user.EmailConfirmed);
        Assert.False(user.PhoneNumberConfirmed);
        Assert.Equal(registration.SessionTokenHash, stored.SessionTokenHash);
        Assert.Equal(registration.InvitationId, stored.InvitationId);
        Assert.Equal(TimeSpan.FromHours(24), stored.ExpiresAtUtc - stored.CreatedAtUtc);
        Assert.Null(stored.CompletedAtUtc);
        Assert.Null(stored.CancelledAtUtc);
    }

    [Theory]
    [InlineData("user")]
    [InlineData("invitation")]
    [InlineData("token")]
    public async Task PendingRegistration_RejectsDuplicateBinding(string duplicate)
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var first = await SeedRegistrationAsync(context);
        var second = await SeedRegistrationAsync(context);
        context.PendingRegistrations.Add(first);
        await context.SaveChangesAsync();

        switch (duplicate)
        {
            case "user": second.UserId = first.UserId; break;
            case "invitation": second.InvitationId = first.InvitationId; break;
            case "token": second.SessionTokenHash = first.SessionTokenHash; break;
        }

        context.PendingRegistrations.Add(second);
        await AssertInvitationConstraintAsync(context, PostgresErrorCodes.UniqueViolation);
    }

    [Theory]
    [InlineData("missing-hash")]
    [InlineData("malformed-hash")]
    [InlineData("early-expiry")]
    [InlineData("late-expiry")]
    [InlineData("completion-before-creation")]
    [InlineData("completion-at-expiry")]
    [InlineData("cancellation-before-creation")]
    [InlineData("completed-and-cancelled")]
    [InlineData("terminal-with-hash")]
    public async Task PendingRegistration_RejectsInconsistentState(string invalid)
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var registration = await SeedRegistrationAsync(context);

        switch (invalid)
        {
            case "missing-hash": registration.SessionTokenHash = null; break;
            case "malformed-hash": registration.SessionTokenHash = "not-a-digest"; break;
            case "early-expiry": registration.ExpiresAtUtc = registration.CreatedAtUtc.AddHours(23); break;
            case "late-expiry": registration.ExpiresAtUtc = registration.CreatedAtUtc.AddHours(25); break;
            case "completion-before-creation":
                registration.SessionTokenHash = null;
                registration.CompletedAtUtc = registration.CreatedAtUtc.AddSeconds(-1); break;
            case "completion-at-expiry":
                registration.SessionTokenHash = null;
                registration.CompletedAtUtc = registration.ExpiresAtUtc; break;
            case "cancellation-before-creation":
                registration.SessionTokenHash = null;
                registration.CancelledAtUtc = registration.CreatedAtUtc.AddSeconds(-1); break;
            case "completed-and-cancelled":
                registration.SessionTokenHash = null;
                registration.CompletedAtUtc = registration.CreatedAtUtc;
                registration.CancelledAtUtc = registration.CreatedAtUtc; break;
            case "terminal-with-hash":
                registration.CancelledAtUtc = registration.CreatedAtUtc; break;
            default: throw new ArgumentOutOfRangeException(nameof(invalid));
        }

        context.PendingRegistrations.Add(registration);
        await AssertInvitationConstraintAsync(context, PostgresErrorCodes.CheckViolation);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PendingRegistration_TerminalRecordsRequireNoSessionDigest(bool completed)
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var registration = await SeedRegistrationAsync(context);
        registration.SessionTokenHash = null;
        if (completed)
        {
            registration.CompletedAtUtc = registration.CreatedAtUtc.AddMinutes(1);
            var account = await context.Users.SingleAsync(item => item.Id == registration.UserId);
            account.IsRegistrationPending = false;
            account.EmailConfirmed = true;
            account.PhoneNumberConfirmed = true;
            account.PasswordHash = "fictional-test-hash";
        }
        else
        {
            registration.CancelledAtUtc = registration.ExpiresAtUtc;
        }

        context.PendingRegistrations.Add(registration);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var stored = await context.PendingRegistrations.SingleAsync(item => item.Id == registration.Id);
        Assert.Null(stored.SessionTokenHash);
        Assert.Equal(registration.CompletedAtUtc, stored.CompletedAtUtc);
        Assert.Equal(registration.CancelledAtUtc, stored.CancelledAtUtc);
    }

    [Theory]
    [InlineData("password")]
    [InlineData("no-email")]
    [InlineData("no-normalized-email")]
    [InlineData("no-phone")]
    [InlineData("malformed-phone")]
    public async Task PendingAccounts_RequireContactsAndRejectPassword(string invalid)
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();

        var user = PendingAccount();
        switch (invalid)
        {
            case "password": user.PasswordHash = "fictional-not-a-password-hash"; break;
            case "no-email": user.Email = null; break;
            case "no-normalized-email": user.NormalizedEmail = null; break;
            case "no-phone": user.PhoneNumber = null; break;
            case "malformed-phone": user.PhoneNumber = "5551234567"; break;
            default: throw new ArgumentOutOfRangeException(nameof(invalid));
        }

        context.Users.Add(user);
        await AssertInvitationConstraintAsync(context, PostgresErrorCodes.CheckViolation);
    }

    [Fact]
    public async Task PendingRegistration_UserDeletionRemovesEnrollmentButNotInvitation()
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var registration = await SeedRegistrationAsync(context);
        context.PendingRegistrations.Add(registration);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        await context.Users.Where(item => item.Id == registration.UserId).ExecuteDeleteAsync();

        Assert.False(await context.PendingRegistrations.AnyAsync(item => item.Id == registration.Id));
        Assert.True(await context.HouseholdInvitations.AnyAsync(item => item.Id == registration.InvitationId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PendingRegistration_RejectsMissingForeignKeys(bool missingUser)
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var registration = await SeedRegistrationAsync(context);

        if (missingUser)
        {
            registration.UserId = Guid.NewGuid();
        }
        else
        {
            registration.InvitationId = Guid.NewGuid();
        }

        context.PendingRegistrations.Add(registration);
        await AssertInvitationConstraintAsync(context, PostgresErrorCodes.ForeignKeyViolation);
    }

    private static CalendarEvent NewTimedCalendarEvent(Guid householdId, Guid userId)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return new CalendarEvent
        {
            HouseholdId = householdId,
            CreatedByUserId = userId,
            Title = "Fictional appointment",
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            StartsAtUtc = new DateTimeOffset(2027, 3, 14, 7, 0, 0, TimeSpan.Zero),
            EndsAtUtc = new DateTimeOffset(2027, 3, 14, 9, 0, 0, TimeSpan.Zero),
            TimeZoneId = "America/Chicago"
        };
    }

    [Fact]
    public async Task CalendarEvents_PreserveTimedInstantsAndAllDayDates()
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var ids = await SeedMembershipAsync(context);
        var timed = NewTimedCalendarEvent(ids.HouseholdId, ids.UserId);
        var allDay = NewTimedCalendarEvent(ids.HouseholdId, ids.UserId);
        allDay.IsAllDay = true;
        allDay.StartsAtUtc = null;
        allDay.EndsAtUtc = null;
        allDay.TimeZoneId = null;
        allDay.StartDate = new DateOnly(2027, 3, 14);
        allDay.EndDateExclusive = new DateOnly(2027, 3, 15);

        context.CalendarEvents.AddRange(timed, allDay);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var storedTimed = await context.CalendarEvents.SingleAsync(item => item.Id == timed.Id);
        var storedAllDay = await context.CalendarEvents.SingleAsync(item => item.Id == allDay.Id);
        Assert.Equal(timed.StartsAtUtc, storedTimed.StartsAtUtc);
        Assert.Equal(timed.EndsAtUtc, storedTimed.EndsAtUtc);
        Assert.Equal("America/Chicago", storedTimed.TimeZoneId);
        Assert.Equal(allDay.StartDate, storedAllDay.StartDate);
        Assert.Equal(allDay.EndDateExclusive, storedAllDay.EndDateExclusive);
        Assert.Null(storedAllDay.StartsAtUtc);
        Assert.Equal(1L, storedTimed.Revision);
    }

    [Theory]
    [InlineData("blank-title")]
    [InlineData("missing-start")]
    [InlineData("backward-time")]
    [InlineData("missing-zone")]
    [InlineData("mixed-time-and-date")]
    [InlineData("missing-all-day-end")]
    [InlineData("empty-all-day-range")]
    [InlineData("invalid-revision")]
    [InlineData("backward-update")]
    [InlineData("missing-deletion-actor")]
    [InlineData("missing-deletion-time")]
    public async Task CalendarEvents_RejectInvalidState(string invalid)
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var ids = await SeedMembershipAsync(context);
        var item = NewTimedCalendarEvent(ids.HouseholdId, ids.UserId);

        switch (invalid)
        {
            case "blank-title": item.Title = "   "; break;
            case "missing-start": item.StartsAtUtc = null; break;
            case "backward-time": item.EndsAtUtc = item.StartsAtUtc; break;
            case "missing-zone": item.TimeZoneId = null; break;
            case "mixed-time-and-date": item.StartDate = new DateOnly(2027, 3, 14); break;
            case "missing-all-day-end":
            case "empty-all-day-range":
                item.IsAllDay = true;
                item.StartsAtUtc = null;
                item.EndsAtUtc = null;
                item.TimeZoneId = null;
                item.StartDate = new DateOnly(2027, 3, 14);
                item.EndDateExclusive = invalid == "empty-all-day-range" ? item.StartDate : null;
                break;
            case "invalid-revision": item.Revision = 0; break;
            case "backward-update": item.UpdatedAtUtc = item.CreatedAtUtc.AddSeconds(-1); break;
            case "missing-deletion-actor": item.DeletedAtUtc = item.CreatedAtUtc; break;
            case "missing-deletion-time": item.DeletedByUserId = ids.UserId; break;
            default: throw new ArgumentOutOfRangeException(nameof(invalid));
        }

        context.CalendarEvents.Add(item);
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation,
            Assert.IsType<PostgresException>(exception.InnerException).SqlState);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CalendarEvents_RejectActorsFromDifferentHouseholds(bool wrongCreator)
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var first = await SeedMembershipAsync(context);
        var second = await SeedMembershipAsync(context);
        var item = NewTimedCalendarEvent(first.HouseholdId,
            wrongCreator ? second.UserId : first.UserId);

        if (!wrongCreator)
        {
            item.DeletedAtUtc = item.CreatedAtUtc;
            item.DeletedByUserId = second.UserId;
        }

        context.CalendarEvents.Add(item);
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation,
            Assert.IsType<PostgresException>(exception.InnerException).SqlState);
    }

    [Fact]
    public async Task CalendarEvents_SoftDeletionPreservesOriginalRecordAndRevision()
    {
        await using var context = await CreateContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var ids = await SeedMembershipAsync(context);
        var item = NewTimedCalendarEvent(ids.HouseholdId, ids.UserId);
        context.CalendarEvents.Add(item);
        await context.SaveChangesAsync();

        item.UpdatedAtUtc = item.CreatedAtUtc.AddMinutes(1);
        item.DeletedAtUtc = item.UpdatedAtUtc;
        item.DeletedByUserId = ids.UserId;
        item.Revision++;
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var stored = await context.CalendarEvents.SingleAsync(e => e.Id == item.Id);
        Assert.Equal(item.CreatedAtUtc, stored.CreatedAtUtc);
        Assert.Equal(item.Title, stored.Title);
        Assert.Equal(item.DeletedAtUtc, stored.DeletedAtUtc);
        Assert.Equal(ids.UserId, stored.DeletedByUserId);
        Assert.Equal(2L, stored.Revision);
    }

}
