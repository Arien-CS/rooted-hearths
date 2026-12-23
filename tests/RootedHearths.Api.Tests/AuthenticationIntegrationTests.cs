using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RootedHearths.Api.Data;
using RootedHearths.Api.Identity;
using Xunit;
using RootedHearths.Api.Households;

namespace RootedHearths.Api.Tests;

[Collection("PostgreSQL integration")]
public class AuthenticationIntegrationTests
{
    private const string TestPassword =
        "FictionalTestPassword-2026";

    private static WebApplicationFactory<Program> CreateFactory(
        WebApplicationFactory<Program> factory)
    {
        var connectionString = Environment.GetEnvironmentVariable(
            "ROOTED_HEARTHS_TEST_CONNECTION")
            ?? throw new InvalidOperationException(
                "Test database connection is missing.");

        var connection = new NpgsqlConnectionStringBuilder(
            connectionString);

        if (connection.Database != "rooted_hearths_test"
            || connection.Username != "rooted_hearths_test_app"
            || connection.Host is not
                ("localhost" or "127.0.0.1" or "::1"))
        {
            throw new InvalidOperationException(
                "Authentication tests require the isolated test database.");
        }

        return factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:RootedHearths"] =
                            connectionString
                    });
            });
        });
    }

    private static async Task<string> CreateTestUserAsync(
        WebApplicationFactory<Program> factory)
    {
        await using var scope =
            factory.Services.CreateAsyncScope();

        var database = scope.ServiceProvider
            .GetRequiredService<RootedHearthsDbContext>();

        await database.Database.MigrateAsync();

        var manager = scope.ServiceProvider
            .GetRequiredService<UserManager<ApplicationUser>>();

        var email = $"test-{Guid.NewGuid():N}@example.test";

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            DisplayName = "Authentication Test User"
        };

        var result = await manager.CreateAsync(
            user, TestPassword);

        Assert.True(result.Succeeded);

        return email;
    }

    private static async Task DeleteTestUserAsync(
        WebApplicationFactory<Program> factory,
        string email)
    {
        await using var scope =
            factory.Services.CreateAsyncScope();

        var manager = scope.ServiceProvider
            .GetRequiredService<UserManager<ApplicationUser>>();

        var user = await manager.FindByEmailAsync(email);

        if (user is not null)
        {
            // Rate-limit rows deliberately outlive individual challenges. Remove
            // only this fixture's known account and destination keys during cleanup.
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var destinations = await database.ContactVerificationChallenges
                .Where(item => item.UserId == user.Id)
                .Select(item => item.Destination)
                .ToListAsync();
            if (user.NormalizedEmail is not null)
            {
                destinations.Add(user.NormalizedEmail);
            }
            if (user.PhoneNumber is not null)
            {
                destinations.Add(user.PhoneNumber);
            }
            var keys = destinations.Select(destination => Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(destination)))).Distinct().ToArray();
            var accountKey = user.Id.ToString("N");
            await database.ContactVerificationRateLimits.Where(item =>
                (item.Scope == ContactVerificationLimitScope.Account && item.ScopeKey == accountKey)
                || (item.Scope == ContactVerificationLimitScope.Destination && keys.Contains(item.ScopeKey)))
                .ExecuteDeleteAsync();

            var result = await manager.DeleteAsync(user);

            Assert.True(result.Succeeded);
        }
    }

    private static async Task<string> GetCsrfTokenAsync(
        HttpClient client)
    {
        var response = await client.GetAsync(
            "/api/auth/csrf");

        Assert.Equal(
            HttpStatusCode.NoContent,
            response.StatusCode);

        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .Single(value => value.StartsWith("XSRF-TOKEN="));

        return Uri.UnescapeDataString(
            cookie.Split(';')[0]["XSRF-TOKEN=".Length..]);
    }

    private static async Task<HttpResponseMessage> LoginAsync(
        HttpClient client,
        string email,
        string password,
        string token)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, "/api/auth/login");

        request.Headers.Add("X-XSRF-TOKEN", token);

        request.Content = JsonContent.Create(new
        {
            Email = email,
            Password = password
        });

        return await client.SendAsync(request);
    }

    [Fact]
    public async Task LoginAndLogout_ManagesAuthenticatedSession()
    {
        using var baseFactory =
            new WebApplicationFactory<Program>();

        using var factory = CreateFactory(baseFactory);

        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });

        var email = await CreateTestUserAsync(factory);

        try
        {
            var anonymousToken = await GetCsrfTokenAsync(client);

            var login = await LoginAsync(
                client, email, TestPassword, anonymousToken);

            Assert.Equal(
                HttpStatusCode.NoContent,
                login.StatusCode);

            var session = await client.GetAsync(
                "/api/auth/session");

            Assert.Equal(
                HttpStatusCode.OK,
                session.StatusCode);

            var authenticatedToken =
                await GetCsrfTokenAsync(client);

            using var logoutRequest = new HttpRequestMessage(
                HttpMethod.Post, "/api/auth/logout");

            logoutRequest.Headers.Add(
                "X-XSRF-TOKEN", authenticatedToken);

            var logout = await client.SendAsync(logoutRequest);

            Assert.Equal(
                HttpStatusCode.NoContent,
                logout.StatusCode);

            var afterLogout = await client.GetAsync(
                "/api/auth/session");

            Assert.Equal(
                HttpStatusCode.Unauthorized,
                afterLogout.StatusCode);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }

    [Fact]
    public async Task RepeatedFailedLogins_TriggerAccountLockout()
    {
        using var baseFactory =
            new WebApplicationFactory<Program>();

        using var factory = CreateFactory(baseFactory);

        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });

        var email = await CreateTestUserAsync(factory);

        try
        {
            var token = await GetCsrfTokenAsync(client);

            for (var attempt = 0; attempt < 5; attempt++)
            {
                var response = await LoginAsync(
                    client,
                    email,
                    "IncorrectTestPassword",
                    token);

                Assert.Equal(
                    HttpStatusCode.Unauthorized,
                    response.StatusCode);
            }

            await using var scope =
                factory.Services.CreateAsyncScope();

            var manager = scope.ServiceProvider
                .GetRequiredService<
                    UserManager<ApplicationUser>>();

            var user = await manager.FindByEmailAsync(email);

            Assert.NotNull(user);

            Assert.True(
                await manager.IsLockedOutAsync(user!));

            var correctPasswordAttempt = await LoginAsync(
                client, email, TestPassword, token);

            Assert.Equal(
                HttpStatusCode.Unauthorized,
                correctPasswordAttempt.StatusCode);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }
    [Fact]
    public async Task Households_EnforceActiveMembershipAccess()
    {
        using var baseFactory =
            new WebApplicationFactory<Program>();

        using var factory = CreateFactory(baseFactory);

        using var ownerClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });

        using var otherClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });

        var ownerEmail = await CreateTestUserAsync(factory);
        var otherEmail = await CreateTestUserAsync(factory);

        try
        {
            var ownerToken = await GetCsrfTokenAsync(ownerClient);

            var ownerLogin = await LoginAsync(
                ownerClient,
                ownerEmail,
                TestPassword,
                ownerToken);

            Assert.Equal(
                HttpStatusCode.NoContent,
                ownerLogin.StatusCode);

            var otherToken = await GetCsrfTokenAsync(otherClient);

            var otherLogin = await LoginAsync(
                otherClient,
                otherEmail,
                TestPassword,
                otherToken);

            Assert.Equal(
                HttpStatusCode.NoContent,
                otherLogin.StatusCode);

            // Creating a household without CSRF protection fails.
            var unsafeRequest = await ownerClient.PostAsJsonAsync(
                "/api/households",
                new { Name = "Unauthorized Creation" });

            Assert.Equal(
                HttpStatusCode.BadRequest,
                unsafeRequest.StatusCode);

            // Create the household with a valid security token.
            ownerToken = await GetCsrfTokenAsync(ownerClient);

            using var createRequest = new HttpRequestMessage(
                HttpMethod.Post, "/api/households");

            createRequest.Headers.Add(
                "X-XSRF-TOKEN", ownerToken);

            createRequest.Content = JsonContent.Create(new
            {
                Name = "Test Household"
            });

            var created = await ownerClient.SendAsync(createRequest);

            Assert.Equal(
                HttpStatusCode.Created,
                created.StatusCode);

            var household = await created.Content
                .ReadFromJsonAsync<HouseholdSummary>();

            Assert.NotNull(household);
            Assert.Equal("Owner", household!.Role);

            // The owner can list their household.
            var ownerHouseholds = await ownerClient
                .GetFromJsonAsync<HouseholdSummary[]>(
                    "/api/households");

            Assert.NotNull(ownerHouseholds);

            Assert.Contains(ownerHouseholds!,
                item => item.Id == household.Id);

            // An unrelated user cannot list or access it.
            var otherHouseholds = await otherClient
                .GetFromJsonAsync<HouseholdSummary[]>(
                    "/api/households");

            Assert.NotNull(otherHouseholds);
            Assert.Empty(otherHouseholds!);

            var unauthorizedAccess = await otherClient.GetAsync(
                $"/api/households/{household.Id}");

            Assert.Equal(
                HttpStatusCode.NotFound,
                unauthorizedAccess.StatusCode);

            // Create a membership as a test fixture.
            await using var scope =
                factory.Services.CreateAsyncScope();

            var database = scope.ServiceProvider
                .GetRequiredService<RootedHearthsDbContext>();

            var otherUser = await database.Users
                .SingleAsync(user => user.Email == otherEmail);

            var membership = new HouseholdMembership
            {
                HouseholdId = household.Id,
                UserId = otherUser.Id,
                Role = HouseholdRole.Member,
                Status = MembershipStatus.Active
            };

            database.HouseholdMemberships.Add(membership);

            await database.SaveChangesAsync();

            var memberAccess = await otherClient.GetAsync(
                $"/api/households/{household.Id}");

            Assert.Equal(
                HttpStatusCode.OK,
                memberAccess.StatusCode);

            // Revoking membership must remove access.
            membership.Status = MembershipStatus.Revoked;

            await database.SaveChangesAsync();

            var revokedAccess = await otherClient.GetAsync(
                $"/api/households/{household.Id}");

            Assert.Equal(
                HttpStatusCode.NotFound,
                revokedAccess.StatusCode);

            var revokedHouseholds = await otherClient
                .GetFromJsonAsync<HouseholdSummary[]>(
                    "/api/households");

            Assert.NotNull(revokedHouseholds);
            Assert.Empty(revokedHouseholds!);
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, otherEmail);
        }
    }

    private static async Task DeleteTestHouseholdsAsync(
        WebApplicationFactory<Program> factory,
        string ownerEmail)
    {
        await using var scope =
            factory.Services.CreateAsyncScope();

        var database = scope.ServiceProvider
            .GetRequiredService<RootedHearthsDbContext>();

        var owner = await database.Users
            .SingleAsync(user => user.Email == ownerEmail);

        var householdIds = await database.HouseholdMemberships
            .Where(membership =>
                membership.UserId == owner.Id
                && membership.Role == HouseholdRole.Owner)
            .Select(membership => membership.HouseholdId)
            .ToListAsync();

        await database.HouseholdInvitations
            .Where(invitation => householdIds.Contains(invitation.HouseholdId))
            .ExecuteDeleteAsync();

        await database.HouseholdMemberRemovalEvents
            .Where(item => householdIds.Contains(item.HouseholdId))
            .ExecuteDeleteAsync();

        await database.HouseholdMemberships
            .Where(membership =>
                householdIds.Contains(membership.HouseholdId))
            .ExecuteDeleteAsync();

        await database.Households
            .Where(household => householdIds.Contains(household.Id))
            .ExecuteDeleteAsync();
    }
    [Fact]
    public async Task HouseholdMembers_OnlyReturnsActiveMembersToAuthorizedCallers()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var ownerClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });
        using var otherClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });
        using var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false
        });

        var ownerEmail = await CreateTestUserAsync(factory);
        var otherEmail = await CreateTestUserAsync(factory);

        try
        {
            var ownerToken = await LoginForInvitationAsync(ownerClient, ownerEmail);
            await LoginForInvitationAsync(otherClient, otherEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                ownerClient, ownerToken, "Member Directory Test");
            var path = $"/api/households/{household.Id}/members";

            using var unauthenticated = await anonymous.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
            using var outsider = await otherClient.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, outsider.StatusCode);
            using var missing = await ownerClient.GetAsync($"/api/households/{Guid.NewGuid()}/members");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

            using var initial = await ownerClient.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
            Assert.True(initial.Headers.CacheControl?.NoStore == true);
            var initialMembers = await initial.Content.ReadFromJsonAsync<HouseholdMemberSummary[]>();
            Assert.NotNull(initialMembers);
            var owner = Assert.Single(initialMembers!);
            Assert.Equal("Owner", owner.Role);
            Assert.True(owner.IsCurrentUser);

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var other = await database.Users.SingleAsync(user => user.Email == otherEmail);
            var membership = new HouseholdMembership
            {
                HouseholdId = household.Id,
                UserId = other.Id,
                Role = HouseholdRole.Member,
                Status = MembershipStatus.Active
            };
            database.HouseholdMemberships.Add(membership);
            await database.SaveChangesAsync();

            using var directoryResponse = await otherClient.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, directoryResponse.StatusCode);
            Assert.True(directoryResponse.Headers.CacheControl?.NoStore == true);
            var directory = await directoryResponse.Content.ReadFromJsonAsync<HouseholdMemberSummary[]>();
            Assert.NotNull(directory);
            Assert.Equal(2, directory!.Length);
            var current = Assert.Single(directory, item => item.IsCurrentUser);
            Assert.Equal(other.Id, current.UserId);
            Assert.Equal("Member", current.Role);
            Assert.Equal(other.DisplayName, current.DisplayName);

            // Assert the actual HTTP contract, not merely DTO deserialization.
            using var json = JsonDocument.Parse(await directoryResponse.Content.ReadAsStringAsync());
            foreach (var row in json.RootElement.EnumerateArray())
            {
                Assert.Equal(new[] { "displayName", "isCurrentUser", "joinedAtUtc", "role", "userId" },
                    row.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray());
            }

            membership.Role = HouseholdRole.Administrator;
            await database.SaveChangesAsync();
            var adminDirectory = await otherClient.GetFromJsonAsync<HouseholdMemberSummary[]>(path);
            Assert.NotNull(adminDirectory);
            Assert.Equal("Administrator", Assert.Single(adminDirectory!, item => item.IsCurrentUser).Role);

            foreach (var status in new[] { MembershipStatus.Inactive, MembershipStatus.Revoked })
            {
                membership.Status = status;
                await database.SaveChangesAsync();
                using var denied = await otherClient.GetAsync(path);
                Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
                var ownerDirectory = await ownerClient.GetFromJsonAsync<HouseholdMemberSummary[]>(path);
                Assert.NotNull(ownerDirectory);
                Assert.Equal(owner.UserId, Assert.Single(ownerDirectory!).UserId);
            }

            using var deletion = await SendApiRequestAsync(ownerClient, HttpMethod.Post,
                $"/api/households/{household.Id}/delete", ownerToken,
                new { ConfirmationName = household.Name });
            Assert.Equal(HttpStatusCode.NoContent, deletion.StatusCode);
            using var deleted = await ownerClient.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, otherEmail);
        }
    }

    [Fact]
    public async Task HouseholdMembers_OnlyOwnersCanChangeNonOwnerRoles()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var ownerClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });
        using var otherClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });
        using var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false
        });
        var ownerEmail = await CreateTestUserAsync(factory);
        var otherEmail = await CreateTestUserAsync(factory);

        try
        {
            var ownerToken = await LoginForInvitationAsync(ownerClient, ownerEmail);
            var otherToken = await LoginForInvitationAsync(otherClient, otherEmail);
            var household = await CreateInvitationTestHouseholdAsync(ownerClient, ownerToken,
                "Role Management Test");

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var owner = await database.Users.SingleAsync(user => user.Email == ownerEmail);
            var other = await database.Users.SingleAsync(user => user.Email == otherEmail);
            var path = $"/api/households/{household.Id}/members/{other.Id}/role";
            var ownerPath = $"/api/households/{household.Id}/members/{owner.Id}/role";

            async Task<HttpStatusCode> ChangeAsync(HttpClient client, string endpoint,
                string? csrf, string expected = "Member", string role = "Administrator")
            {
                using var response = await SendApiRequestAsync(client, HttpMethod.Patch, endpoint,
                    csrf, new { ExpectedRole = expected, Role = role });
                return response.StatusCode;
            }

            Assert.Equal(HttpStatusCode.Unauthorized, await ChangeAsync(anonymous, path, null));
            Assert.Equal(HttpStatusCode.NotFound, await ChangeAsync(otherClient, path, otherToken));
            Assert.Equal(HttpStatusCode.NotFound, await ChangeAsync(ownerClient, path, ownerToken));

            var membership = new HouseholdMembership
            {
                HouseholdId = household.Id,
                UserId = other.Id,
                Role = HouseholdRole.Member,
                Status = MembershipStatus.Active
            };
            database.HouseholdMemberships.Add(membership);
            await database.SaveChangesAsync();

            Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync(ownerClient, path, null));
            Assert.Equal(HttpStatusCode.Forbidden, await ChangeAsync(otherClient, path, otherToken));
            Assert.Equal(HttpStatusCode.Forbidden, await ChangeAsync(ownerClient, ownerPath, ownerToken));
            Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync(ownerClient, path, ownerToken,
                role: "Owner"));
            Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync(ownerClient, path, ownerToken,
                expected: "0", role: "1"));
            Assert.Equal(HttpStatusCode.NotFound, await ChangeAsync(ownerClient,
                $"/api/households/{Guid.NewGuid()}/members/{other.Id}/role", ownerToken));

            // Both callers submit from the same snapshot. The database lock and
            // expected-role guard allow exactly one promotion.
            var simultaneous = await Task.WhenAll(
                ChangeAsync(ownerClient, path, ownerToken),
                ChangeAsync(ownerClient, path, ownerToken));
            Assert.Contains(HttpStatusCode.NoContent, simultaneous);
            Assert.Contains(HttpStatusCode.Conflict, simultaneous);

            var directory = await otherClient.GetFromJsonAsync<HouseholdMemberSummary[]>(
                $"/api/households/{household.Id}/members");
            Assert.NotNull(directory);
            Assert.Equal("Administrator", Assert.Single(directory!, member => member.IsCurrentUser).Role);

            // A promoted user can use existing administrator permissions on
            // their same session, but cannot manage roles.
            using var renamed = await SendApiRequestAsync(otherClient, HttpMethod.Patch,
                $"/api/households/{household.Id}", otherToken, new { Name = "Renamed by admin" });
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, await ChangeAsync(otherClient, ownerPath, otherToken,
                "Administrator", "Member"));
            Assert.Equal(HttpStatusCode.NoContent, await ChangeAsync(ownerClient, path, ownerToken,
                "Administrator", "Member"));
            using var deniedRename = await SendApiRequestAsync(otherClient, HttpMethod.Patch,
                $"/api/households/{household.Id}", otherToken, new { Name = "Denied rename" });
            Assert.Equal(HttpStatusCode.Forbidden, deniedRename.StatusCode);

            await database.Entry(membership).ReloadAsync();
            Assert.Equal(HouseholdRole.Member, membership.Role);
            // Simulate another owner, which this endpoint must never demote.
            membership.Role = HouseholdRole.Owner;
            await database.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.Forbidden, await ChangeAsync(ownerClient, path, ownerToken,
                "Administrator", "Member"));
            await database.Entry(membership).ReloadAsync();
            Assert.Equal(HouseholdRole.Owner, membership.Role);

            membership.Role = HouseholdRole.Member;
            membership.Status = MembershipStatus.Inactive;
            await database.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.NotFound, await ChangeAsync(ownerClient, path, ownerToken));
            membership.Status = MembershipStatus.Revoked;
            await database.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.NotFound, await ChangeAsync(ownerClient, path, ownerToken));
            membership.Status = MembershipStatus.Active;
            await database.SaveChangesAsync();
            using var deletion = await SendApiRequestAsync(ownerClient, HttpMethod.Post,
                $"/api/households/{household.Id}/delete", ownerToken,
                new { ConfirmationName = "Renamed by admin" });
            Assert.Equal(HttpStatusCode.NoContent, deletion.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, await ChangeAsync(ownerClient, path, ownerToken));
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, otherEmail);
        }
    }

    [Fact]
    public async Task HouseholdMembers_RemovalRevokesOnlyTheTargetMembershipAndAuditsOnce()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var ownerClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false, HandleCookies = true
        });
        using var adminClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false, HandleCookies = true
        });
        using var memberClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false, HandleCookies = true
        });
        using var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false, HandleCookies = false
        });
        var ownerEmail = await CreateTestUserAsync(factory);
        var adminEmail = await CreateTestUserAsync(factory);
        var memberEmail = await CreateTestUserAsync(factory);

        try
        {
            var ownerToken = await LoginForInvitationAsync(ownerClient, ownerEmail);
            var adminToken = await LoginForInvitationAsync(adminClient, adminEmail);
            var memberToken = await LoginForInvitationAsync(memberClient, memberEmail);
            var household = await CreateInvitationTestHouseholdAsync(ownerClient, ownerToken,
                "Membership Removal Test");
            var otherHousehold = await CreateInvitationTestHouseholdAsync(memberClient, memberToken,
                "Untouched Household");

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var owner = await database.Users.SingleAsync(user => user.Email == ownerEmail);
            var admin = await database.Users.SingleAsync(user => user.Email == adminEmail);
            var member = await database.Users.SingleAsync(user => user.Email == memberEmail);
            var path = $"/api/households/{household.Id}";
            string RemovePath(Guid targetId) => $"{path}/members/{targetId}/remove";

            async Task<HttpStatusCode> RemoveAsync(HttpClient client, Guid targetId,
                string? csrf, string expected = "Member")
            {
                using var response = await SendApiRequestAsync(client, HttpMethod.Post,
                    RemovePath(targetId), csrf, new { ExpectedRole = expected });
                return response.StatusCode;
            }

            Assert.Equal(HttpStatusCode.Unauthorized,
                await RemoveAsync(anonymous, member.Id, null));
            Assert.Equal(HttpStatusCode.NotFound,
                await RemoveAsync(memberClient, owner.Id, memberToken));
            Assert.Equal(HttpStatusCode.NotFound,
                await RemoveAsync(ownerClient, member.Id, ownerToken));
            var administratorMembership = new HouseholdMembership
            {
                HouseholdId = household.Id, UserId = admin.Id,
                Role = HouseholdRole.Administrator, Status = MembershipStatus.Active
            };
            var memberMembership = new HouseholdMembership
            {
                HouseholdId = household.Id, UserId = member.Id,
                Role = HouseholdRole.Member, Status = MembershipStatus.Active
            };
            database.HouseholdMemberships.AddRange(administratorMembership, memberMembership);
            await database.SaveChangesAsync();

            Assert.Equal(HttpStatusCode.BadRequest, await RemoveAsync(ownerClient, member.Id, null));
            Assert.Equal(HttpStatusCode.Forbidden,
                await RemoveAsync(memberClient, admin.Id, memberToken, "Administrator"));
            Assert.Equal(HttpStatusCode.Forbidden,
                await RemoveAsync(adminClient, admin.Id, adminToken, "Administrator"));
            Assert.Equal(HttpStatusCode.Forbidden,
                await RemoveAsync(adminClient, owner.Id, adminToken));
            Assert.Equal(HttpStatusCode.Forbidden,
                await RemoveAsync(ownerClient, owner.Id, ownerToken));
            Assert.Equal(HttpStatusCode.BadRequest,
                await RemoveAsync(ownerClient, member.Id, ownerToken, "0"));
            Assert.Equal(HttpStatusCode.Conflict,
                await RemoveAsync(ownerClient, member.Id, ownerToken, "Administrator"));

            memberMembership.Role = HouseholdRole.Administrator;
            await database.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.Forbidden,
                await RemoveAsync(adminClient, member.Id, adminToken, "Administrator"));
            memberMembership.Role = HouseholdRole.Owner;
            await database.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.Forbidden,
                await RemoveAsync(ownerClient, member.Id, ownerToken));
            memberMembership.Role = HouseholdRole.Member;
            await database.SaveChangesAsync();

            Assert.False(await database.HouseholdMemberRemovalEvents
                .AnyAsync(item => item.HouseholdId == household.Id));

            // Two submissions race on the same membership; only one may revoke
            // the row and write its audit event.
            var outcomes = await Task.WhenAll(
                RemoveAsync(adminClient, member.Id, adminToken),
                RemoveAsync(adminClient, member.Id, adminToken));
            Assert.Contains(HttpStatusCode.NoContent, outcomes);
            Assert.Contains(HttpStatusCode.NotFound, outcomes);

            await database.Entry(memberMembership).ReloadAsync();
            Assert.Equal(MembershipStatus.Revoked, memberMembership.Status);
            Assert.Equal(HouseholdRole.Member, memberMembership.Role);
            var audit = Assert.Single(await database.HouseholdMemberRemovalEvents.AsNoTracking()
                .Where(item => item.HouseholdId == household.Id).ToListAsync());
            Assert.Equal(admin.Id, audit.ActorUserId);
            Assert.Equal(member.Id, audit.TargetUserId);
            Assert.Equal(HouseholdRole.Member, audit.PreviousRole);
            Assert.NotEqual(default, audit.OccurredAtUtc);

            using var deniedDetail = await memberClient.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, deniedDetail.StatusCode);
            using var deniedDirectory = await memberClient.GetAsync($"{path}/members");
            Assert.Equal(HttpStatusCode.NotFound, deniedDirectory.StatusCode);
            var list = await memberClient.GetFromJsonAsync<HouseholdSummary[]>("/api/households");
            Assert.NotNull(list);
            Assert.DoesNotContain(list!, item => item.Id == household.Id);
            Assert.Contains(list!, item => item.Id == otherHousehold.Id);
            using var otherDetail = await memberClient.GetAsync($"/api/households/{otherHousehold.Id}");
            Assert.Equal(HttpStatusCode.OK, otherDetail.StatusCode);

            var directory = await ownerClient.GetFromJsonAsync<HouseholdMemberSummary[]>($"{path}/members");
            Assert.NotNull(directory);
            Assert.DoesNotContain(directory!, item => item.UserId == member.Id);

            Assert.Equal(HttpStatusCode.NoContent,
                await RemoveAsync(ownerClient, admin.Id, ownerToken, "Administrator"));
            using var deniedAdmin = await SendApiRequestAsync(adminClient, HttpMethod.Patch,
                path, adminToken, new { Name = "Denied rename" });
            Assert.Equal(HttpStatusCode.NotFound, deniedAdmin.StatusCode);
            Assert.Equal(2, await database.HouseholdMemberRemovalEvents
                .CountAsync(item => item.HouseholdId == household.Id));
            Assert.True(await database.Users.AnyAsync(item => item.Id == member.Id));
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, memberEmail);
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, adminEmail);
            await DeleteTestUserAsync(factory, memberEmail);
        }
    }

    [Fact]
    public async Task HouseholdMembers_DeparturePreservesAccountsAndLastActiveOwner()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        WebApplicationFactoryClientOptions options = new()
        {
            AllowAutoRedirect = false, HandleCookies = true
        };
        using var ownerClient = factory.CreateClient(options);
        using var secondOwnerClient = factory.CreateClient(options);
        using var adminClient = factory.CreateClient(options);
        using var memberClient = factory.CreateClient(options);
        using var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false, HandleCookies = false
        });
        var ownerEmail = await CreateTestUserAsync(factory);
        var secondOwnerEmail = await CreateTestUserAsync(factory);
        var adminEmail = await CreateTestUserAsync(factory);
        var memberEmail = await CreateTestUserAsync(factory);

        try
        {
            var ownerToken = await LoginForInvitationAsync(ownerClient, ownerEmail);
            var secondOwnerToken = await LoginForInvitationAsync(secondOwnerClient, secondOwnerEmail);
            var adminToken = await LoginForInvitationAsync(adminClient, adminEmail);
            var memberToken = await LoginForInvitationAsync(memberClient, memberEmail);
            var household = await CreateInvitationTestHouseholdAsync(ownerClient, ownerToken,
                "Voluntary Departure Test");
            var otherHousehold = await CreateInvitationTestHouseholdAsync(memberClient, memberToken,
                "Preserved Household");
            var path = $"/api/households/{household.Id}";

            async Task<HttpStatusCode> LeaveAsync(HttpClient client, string? csrf, string expected)
            {
                using var response = await SendApiRequestAsync(client, HttpMethod.Post,
                    $"{path}/leave", csrf, new { ExpectedRole = expected });
                return response.StatusCode;
            }

            Assert.Equal(HttpStatusCode.Unauthorized, await LeaveAsync(anonymous, null, "Member"));
            Assert.Equal(HttpStatusCode.NotFound, await LeaveAsync(memberClient, memberToken, "Member"));
            Assert.Equal(HttpStatusCode.BadRequest, await LeaveAsync(ownerClient, null, "Owner"));
            Assert.Equal(HttpStatusCode.BadRequest, await LeaveAsync(ownerClient, ownerToken, "0"));
            Assert.Equal(HttpStatusCode.Conflict, await LeaveAsync(ownerClient, ownerToken, "Member"));
            Assert.Equal(HttpStatusCode.Forbidden, await LeaveAsync(ownerClient, ownerToken, "Owner"));

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var owner = await database.Users.SingleAsync(user => user.Email == ownerEmail);
            var secondOwner = await database.Users.SingleAsync(user => user.Email == secondOwnerEmail);
            var admin = await database.Users.SingleAsync(user => user.Email == adminEmail);
            var member = await database.Users.SingleAsync(user => user.Email == memberEmail);
            var secondOwnerMembership = new HouseholdMembership
            {
                HouseholdId = household.Id, UserId = secondOwner.Id,
                Role = HouseholdRole.Owner, Status = MembershipStatus.Inactive
            };
            database.HouseholdMemberships.AddRange(secondOwnerMembership,
                new HouseholdMembership
                {
                    HouseholdId = household.Id, UserId = admin.Id,
                    Role = HouseholdRole.Administrator, Status = MembershipStatus.Active
                },
                new HouseholdMembership
                {
                    HouseholdId = household.Id, UserId = member.Id,
                    Role = HouseholdRole.Member, Status = MembershipStatus.Active
                });
            await database.SaveChangesAsync();

            Assert.Equal(HttpStatusCode.Forbidden, await LeaveAsync(ownerClient, ownerToken, "Owner"));
            secondOwnerMembership.Status = MembershipStatus.Revoked;
            await database.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.Forbidden, await LeaveAsync(ownerClient, ownerToken, "Owner"));
            Assert.False(await database.HouseholdMemberRemovalEvents.AnyAsync(item =>
                item.HouseholdId == household.Id));

            // Members and administrators may leave, even while the household
            // has only one active owner. A duplicate request cannot audit twice.
            Assert.Equal(HttpStatusCode.NoContent, await LeaveAsync(memberClient, memberToken, "Member"));
            Assert.Equal(HttpStatusCode.NotFound, await LeaveAsync(memberClient, memberToken, "Member"));
            Assert.Equal(HttpStatusCode.NoContent, await LeaveAsync(adminClient, adminToken, "Administrator"));
            using var deniedDirectory = await memberClient.GetAsync($"{path}/members");
            Assert.Equal(HttpStatusCode.NotFound, deniedDirectory.StatusCode);
            using var deniedAdmin = await SendApiRequestAsync(adminClient, HttpMethod.Patch,
                path, adminToken, new { Name = "Denied rename" });
            Assert.Equal(HttpStatusCode.NotFound, deniedAdmin.StatusCode);
            using var preserved = await memberClient.GetAsync($"/api/households/{otherHousehold.Id}");
            Assert.Equal(HttpStatusCode.OK, preserved.StatusCode);
            var list = await memberClient.GetFromJsonAsync<HouseholdSummary[]>("/api/households");
            Assert.NotNull(list);
            Assert.Equal(otherHousehold.Id, Assert.Single(list!).Id);

            // Explicit fixture setup creates a second owner. Production owner
            // transfer/reinstatement is not part of this endpoint.
            secondOwnerMembership.Status = MembershipStatus.Active;
            await database.SaveChangesAsync();
            var outcomes = await Task.WhenAll(
                LeaveAsync(ownerClient, ownerToken, "Owner"),
                LeaveAsync(secondOwnerClient, secondOwnerToken, "Owner"));
            Assert.Contains(HttpStatusCode.NoContent, outcomes);
            Assert.Contains(HttpStatusCode.Forbidden, outcomes);

            var memberships = await database.HouseholdMemberships.AsNoTracking()
                .Where(item => item.HouseholdId == household.Id).ToListAsync();
            var remainingOwner = Assert.Single(memberships,
                item => item.Role == HouseholdRole.Owner && item.Status == MembershipStatus.Active);
            Assert.Equal(3, memberships.Count(item => item.Status == MembershipStatus.Revoked));
            var events = await database.HouseholdMemberRemovalEvents.AsNoTracking()
                .Where(item => item.HouseholdId == household.Id).ToListAsync();
            Assert.Equal(3, events.Count);
            Assert.All(events, item => Assert.Equal(item.ActorUserId, item.TargetUserId));
            Assert.Equal(HouseholdRole.Member,
                Assert.Single(events, item => item.TargetUserId == member.Id).PreviousRole);
            Assert.Equal(HouseholdRole.Administrator,
                Assert.Single(events, item => item.TargetUserId == admin.Id).PreviousRole);
            var ownerEvent = Assert.Single(events, item => item.PreviousRole == HouseholdRole.Owner);
            Assert.NotEqual(remainingOwner.UserId, ownerEvent.TargetUserId);
            Assert.True(ownerEvent.TargetUserId == owner.Id || ownerEvent.TargetUserId == secondOwner.Id);
            Assert.Equal(4, await database.Users.CountAsync(item =>
                item.Id == owner.Id || item.Id == secondOwner.Id || item.Id == member.Id || item.Id == admin.Id));

            var remainingClient = remainingOwner.UserId == owner.Id ? ownerClient : secondOwnerClient;
            var remainingToken = remainingOwner.UserId == owner.Id ? ownerToken : secondOwnerToken;
            var departedClient = remainingOwner.UserId == owner.Id ? secondOwnerClient : ownerClient;
            using var deniedOwner = await departedClient.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, deniedOwner.StatusCode);
            using var deletion = await SendApiRequestAsync(remainingClient, HttpMethod.Post,
                $"{path}/delete", remainingToken, new { ConfirmationName = household.Name });
            Assert.Equal(HttpStatusCode.NoContent, deletion.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, await LeaveAsync(remainingClient, remainingToken, "Owner"));
            Assert.Equal(3, await database.HouseholdMemberRemovalEvents.CountAsync(item =>
                item.HouseholdId == household.Id));
        }
        finally
        {
            // Cleanup includes revoked owners, so either race outcome is safe.
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestHouseholdsAsync(factory, memberEmail);
            await DeleteTestHouseholdsAsync(factory, secondOwnerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, secondOwnerEmail);
            await DeleteTestUserAsync(factory, adminEmail);
            await DeleteTestUserAsync(factory, memberEmail);
        }
    }

    [Fact]
    public async Task Households_PreventDuplicateNamesPerUser()
    {
        using var baseFactory =
            new WebApplicationFactory<Program>();

        using var factory = CreateFactory(baseFactory);

        using var firstClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });

        using var secondClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });

        var firstEmail = await CreateTestUserAsync(factory);
        var secondEmail = await CreateTestUserAsync(factory);

        try
        {
            var firstLogin = await LoginAsync(
                firstClient,
                firstEmail,
                TestPassword,
                await GetCsrfTokenAsync(firstClient));

            var secondLogin = await LoginAsync(
                secondClient,
                secondEmail,
                TestPassword,
                await GetCsrfTokenAsync(secondClient));

            Assert.Equal(
                HttpStatusCode.NoContent,
                firstLogin.StatusCode);

            Assert.Equal(
                HttpStatusCode.NoContent,
                secondLogin.StatusCode);

            var firstToken = await GetCsrfTokenAsync(firstClient);
            var secondToken = await GetCsrfTokenAsync(secondClient);

            async Task<HttpStatusCode> CreateHouseholdAsync(
                HttpClient client,
                string token,
                string name)
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Post,
                    "/api/households");

                request.Headers.Add("X-XSRF-TOKEN", token);

                request.Content = JsonContent.Create(new
                {
                    Name = name
                });

                using var response = await client.SendAsync(request);

                return response.StatusCode;
            }

            Assert.Equal(
                HttpStatusCode.Created,
                await CreateHouseholdAsync(
                    firstClient, firstToken, "Test Household"));

            // Exact duplicate.
            Assert.Equal(
                HttpStatusCode.Conflict,
                await CreateHouseholdAsync(
                    firstClient, firstToken, "Test Household"));

            // Different capitalization.
            Assert.Equal(
                HttpStatusCode.Conflict,
                await CreateHouseholdAsync(
                    firstClient, firstToken, "TEST HOUSEHOLD"));

            // Surrounding whitespace.
            Assert.Equal(
                HttpStatusCode.Conflict,
                await CreateHouseholdAsync(
                    firstClient, firstToken, " Test Household "));

            // An unrelated user may use the same name.
            Assert.Equal(
                HttpStatusCode.Created,
                await CreateHouseholdAsync(
                    secondClient, secondToken, "Test Household"));

            // Simultaneous creation requests.
            var results = await Task.WhenAll(
                CreateHouseholdAsync(
                    firstClient, firstToken, "Concurrent Household"),
                CreateHouseholdAsync(
                    firstClient, firstToken, "Concurrent Household"));

            Assert.Single(results, status => status == HttpStatusCode.Created);

            Assert.Single(results, status => status == HttpStatusCode.Conflict);
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, firstEmail);
            await DeleteTestHouseholdsAsync(factory, secondEmail);

            await DeleteTestUserAsync(factory, firstEmail);
            await DeleteTestUserAsync(factory, secondEmail);
        }
    }


    [Fact]
    public async Task Households_RenamingEnforcesPermissions()
    {
        using var baseFactory =
            new WebApplicationFactory<Program>();

        using var factory = CreateFactory(baseFactory);

        using var ownerClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });

        using var otherClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });

        var ownerEmail = await CreateTestUserAsync(factory);
        var otherEmail = await CreateTestUserAsync(factory);

        try
        {
            var ownerLogin = await LoginAsync(
                ownerClient,
                ownerEmail,
                TestPassword,
                await GetCsrfTokenAsync(ownerClient));

            var otherLogin = await LoginAsync(
                otherClient,
                otherEmail,
                TestPassword,
                await GetCsrfTokenAsync(otherClient));

            Assert.Equal(
                HttpStatusCode.NoContent,
                ownerLogin.StatusCode);

            Assert.Equal(
                HttpStatusCode.NoContent,
                otherLogin.StatusCode);

            var ownerToken = await GetCsrfTokenAsync(ownerClient);
            var otherToken = await GetCsrfTokenAsync(otherClient);

            async Task<HouseholdSummary> CreateHouseholdAsync(
                string name)
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Post,
                    "/api/households");

                request.Headers.Add("X-XSRF-TOKEN", ownerToken);
                request.Content = JsonContent.Create(new { Name = name });

                using var response =
                    await ownerClient.SendAsync(request);

                Assert.Equal(
                    HttpStatusCode.Created,
                    response.StatusCode);

                var household = await response.Content
                    .ReadFromJsonAsync<HouseholdSummary>();

                Assert.NotNull(household);

                return household!;
            }

            var household =
                await CreateHouseholdAsync("Original Household");

            await CreateHouseholdAsync("Existing Household");

            async Task<HttpStatusCode> RenameAsync(
                HttpClient client,
                string? token,
                string name)
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Patch,
                    $"/api/households/{household.Id}");

                if (token is not null)
                {
                    request.Headers.Add("X-XSRF-TOKEN", token);
                }

                request.Content = JsonContent.Create(new { Name = name });

                using var response = await client.SendAsync(request);

                return response.StatusCode;
            }

            // Owner cannot rename without CSRF protection.
            Assert.Equal(
                HttpStatusCode.BadRequest,
                await RenameAsync(
                    ownerClient, null, "Unsafe Rename"));

            // Empty household names are rejected.
            Assert.Equal(
                HttpStatusCode.BadRequest,
                await RenameAsync(
                    ownerClient, ownerToken, " "));

            // Unrelated users cannot rename the household.
            Assert.Equal(
                HttpStatusCode.NotFound,
                await RenameAsync(
                    otherClient, otherToken, "Unauthorized Rename"));

            // Owner cannot rename to an existing household name.
            Assert.Equal(
                HttpStatusCode.Conflict,
                await RenameAsync(
                    ownerClient, ownerToken, "existing household"));

            // Owner can rename successfully.
            Assert.Equal(
                HttpStatusCode.OK,
                await RenameAsync(
                    ownerClient, ownerToken, "Renamed Household"));

            // Create a regular member as a test fixture.
            await using var scope =
                factory.Services.CreateAsyncScope();

            var database = scope.ServiceProvider
                .GetRequiredService<RootedHearthsDbContext>();

            var otherUser = await database.Users
                .SingleAsync(user => user.Email == otherEmail);

            var membership = new HouseholdMembership
            {
                HouseholdId = household.Id,
                UserId = otherUser.Id,
                Role = HouseholdRole.Member,
                Status = MembershipStatus.Active
            };

            database.HouseholdMemberships.Add(membership);

            await database.SaveChangesAsync();

            // Regular member cannot rename the household.
            Assert.Equal(
                HttpStatusCode.Forbidden,
                await RenameAsync(
                    otherClient, otherToken, "Member Rename"));

            // Administrator can rename the household.
            membership.Role = HouseholdRole.Administrator;

            await database.SaveChangesAsync();

            Assert.Equal(
                HttpStatusCode.OK,
                await RenameAsync(
                    otherClient, otherToken, "Administrator Rename"));

            // Revoked administrator cannot rename the household.
            membership.Status = MembershipStatus.Revoked;

            await database.SaveChangesAsync();

            Assert.Equal(
                HttpStatusCode.NotFound,
                await RenameAsync(
                    otherClient, otherToken, "Revoked Rename"));

            // Confirm that the authorized rename persisted.
            var updated = await ownerClient
                .GetFromJsonAsync<HouseholdSummary>(
                    $"/api/households/{household.Id}");

            Assert.NotNull(updated);
            Assert.Equal("Administrator Rename", updated!.Name);
            Assert.Equal("Owner", updated.Role);
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, otherEmail);
        }
    }

    [Fact]
    public async Task Households_SoftDeletionEnforcesOwnershipAndPreservesData()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);

        using var ownerClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });

        using var otherClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });

        var ownerEmail = await CreateTestUserAsync(factory);
        var otherEmail = await CreateTestUserAsync(factory);

        try
        {
            using var ownerLogin = await LoginAsync(
                ownerClient, ownerEmail, TestPassword,
                await GetCsrfTokenAsync(ownerClient));
            using var otherLogin = await LoginAsync(
                otherClient, otherEmail, TestPassword,
                await GetCsrfTokenAsync(otherClient));

            Assert.Equal(HttpStatusCode.NoContent, ownerLogin.StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, otherLogin.StatusCode);

            var ownerToken = await GetCsrfTokenAsync(ownerClient);
            var otherToken = await GetCsrfTokenAsync(otherClient);
            const string name = "Deletion Test Household";

            async Task<HouseholdSummary> CreateAsync()
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Post, "/api/households");
                request.Headers.Add("X-XSRF-TOKEN", ownerToken);
                request.Content = JsonContent.Create(new { Name = name });

                using var response = await ownerClient.SendAsync(request);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);

                var result = await response.Content
                    .ReadFromJsonAsync<HouseholdSummary>();
                Assert.NotNull(result);
                return result!;
            }

            var household = await CreateAsync();
            var url = $"/api/households/{household.Id}";

            async Task<HttpStatusCode> DeleteAsync(
                HttpClient client,
                string? token,
                string confirmation)
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Post, url + "/delete");

                if (token is not null)
                {
                    request.Headers.Add("X-XSRF-TOKEN", token);
                }

                request.Content = JsonContent.Create(new
                {
                    ConfirmationName = confirmation
                });

                using var response = await client.SendAsync(request);
                return response.StatusCode;
            }

            Assert.Equal(HttpStatusCode.BadRequest,
                await DeleteAsync(ownerClient, null, name));
            Assert.Equal(HttpStatusCode.BadRequest,
                await DeleteAsync(ownerClient, ownerToken, "Wrong name"));
            Assert.Equal(HttpStatusCode.BadRequest,
                await DeleteAsync(ownerClient, ownerToken, name.ToUpperInvariant()));
            Assert.Equal(HttpStatusCode.NotFound,
                await DeleteAsync(otherClient, otherToken, name));

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider
                .GetRequiredService<RootedHearthsDbContext>();

            var owner = await database.Users.SingleAsync(
                user => user.Email == ownerEmail);
            var otherUser = await database.Users.SingleAsync(
                user => user.Email == otherEmail);

            var membership = new HouseholdMembership
            {
                HouseholdId = household.Id,
                UserId = otherUser.Id,
                Role = HouseholdRole.Member,
                Status = MembershipStatus.Active
            };
            database.HouseholdMemberships.Add(membership);
            await database.SaveChangesAsync();

            Assert.Equal(HttpStatusCode.Forbidden,
                await DeleteAsync(otherClient, otherToken, name));

            membership.Role = HouseholdRole.Administrator;
            await database.SaveChangesAsync();

            Assert.Equal(HttpStatusCode.Forbidden,
                await DeleteAsync(otherClient, otherToken, name));

            membership.Status = MembershipStatus.Revoked;
            await database.SaveChangesAsync();

            Assert.Equal(HttpStatusCode.NotFound,
                await DeleteAsync(otherClient, otherToken, name));

            membership.Status = MembershipStatus.Active;
            await database.SaveChangesAsync();

            var before = await ownerClient.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);

            Assert.Equal(HttpStatusCode.NoContent,
                await DeleteAsync(ownerClient, ownerToken, name));
            Assert.Equal(HttpStatusCode.NotFound,
                await DeleteAsync(ownerClient, ownerToken, name));

            using var ownerDetail = await ownerClient.GetAsync(url);
            using var otherDetail = await otherClient.GetAsync(url);
            Assert.Equal(HttpStatusCode.NotFound, ownerDetail.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, otherDetail.StatusCode);

            var ownerList = await ownerClient
                .GetFromJsonAsync<HouseholdSummary[]>("/api/households");
            var otherList = await otherClient
                .GetFromJsonAsync<HouseholdSummary[]>("/api/households");
            Assert.NotNull(ownerList);
            Assert.NotNull(otherList);
            Assert.Empty(ownerList!);
            Assert.Empty(otherList!);

            using var renameRequest = new HttpRequestMessage(
                HttpMethod.Patch, url);
            renameRequest.Headers.Add("X-XSRF-TOKEN", ownerToken);
            renameRequest.Content = JsonContent.Create(new { Name = "Hidden" });
            using var rename = await ownerClient.SendAsync(renameRequest);
            Assert.Equal(HttpStatusCode.NotFound, rename.StatusCode);

            var deleted = await database.Households.AsNoTracking()
                .SingleAsync(item => item.Id == household.Id);
            Assert.NotNull(deleted.DeletedAtUtc);
            Assert.Equal<Guid?>(owner.Id, deleted.DeletedByUserId);
            Assert.Equal(name, deleted.Name);
            Assert.Equal(2, await database.HouseholdMemberships.CountAsync(
                item => item.HouseholdId == household.Id));

            // Deleted names no longer block creation.
            var replacement = await CreateAsync();
            Assert.NotEqual(household.Id, replacement.Id);
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, otherEmail);
        }
    }
    [Fact]
    public async Task Households_RestoreRequiresOwnerAndValidRecoveryWindow()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);

        using var ownerClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });
        using var otherClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });

        var ownerEmail = await CreateTestUserAsync(factory);
        var otherEmail = await CreateTestUserAsync(factory);

        try
        {
            using var ownerLogin = await LoginAsync(
                ownerClient, ownerEmail, TestPassword,
                await GetCsrfTokenAsync(ownerClient));
            using var otherLogin = await LoginAsync(
                otherClient, otherEmail, TestPassword,
                await GetCsrfTokenAsync(otherClient));
            Assert.Equal(HttpStatusCode.NoContent, ownerLogin.StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, otherLogin.StatusCode);

            var ownerToken = await GetCsrfTokenAsync(ownerClient);
            var otherToken = await GetCsrfTokenAsync(otherClient);

            async Task<HttpResponseMessage> ActionAsync(
                HttpClient client, string? token, HttpMethod method,
                string url, object? body = null)
            {
                using var request = new HttpRequestMessage(method, url);
                if (token is not null)
                {
                    request.Headers.Add("X-XSRF-TOKEN", token);
                }

                if (body is not null)
                {
                    request.Content = JsonContent.Create(body);
                }

                return await client.SendAsync(request);
            }

            async Task<HouseholdSummary> CreateAsync(string name)
            {
                using var response = await ActionAsync(
                    ownerClient, ownerToken, HttpMethod.Post,
                    "/api/households", new { Name = name });
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                var household = await response.Content
                    .ReadFromJsonAsync<HouseholdSummary>();
                Assert.NotNull(household);
                return household!;
            }

            async Task DeleteAsync(HouseholdSummary household)
            {
                using var response = await ActionAsync(
                    ownerClient, ownerToken, HttpMethod.Post,
                    $"/api/households/{household.Id}/delete",
                    new { ConfirmationName = household.Name });
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            }

            async Task<HttpStatusCode> RestoreAsync(
                HttpClient client, string? token, Guid id)
            {
                using var response = await ActionAsync(
                    client, token, HttpMethod.Post,
                    $"/api/households/{id}/restore");
                return response.StatusCode;
            }

            var household = await CreateAsync("Restore Test Household");
            await DeleteAsync(household);

            var deleted = await ownerClient
                .GetFromJsonAsync<DeletedHouseholdSummary[]>("/api/households/deleted");
            var entry = Assert.Single(deleted!);
            Assert.Equal(household.Id, entry.Id);
            Assert.Equal(entry.DeletedAtUtc.AddDays(30), entry.RestoreUntilUtc);

            Assert.Equal(HttpStatusCode.BadRequest,
                await RestoreAsync(ownerClient, null, household.Id));
            Assert.Equal(HttpStatusCode.NotFound,
                await RestoreAsync(otherClient, otherToken, household.Id));

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider
                .GetRequiredService<RootedHearthsDbContext>();
            var otherUser = await database.Users.SingleAsync(
                user => user.Email == otherEmail);

            var membership = new HouseholdMembership
            {
                HouseholdId = household.Id,
                UserId = otherUser.Id,
                Role = HouseholdRole.Administrator,
                Status = MembershipStatus.Active
            };
            database.HouseholdMemberships.Add(membership);
            await database.SaveChangesAsync();

            Assert.Equal(HttpStatusCode.Forbidden,
                await RestoreAsync(otherClient, otherToken, household.Id));
            var otherDeleted = await otherClient
                .GetFromJsonAsync<DeletedHouseholdSummary[]>("/api/households/deleted");
            Assert.Empty(otherDeleted!);

            membership.Status = MembershipStatus.Revoked;
            await database.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.NotFound,
                await RestoreAsync(otherClient, otherToken, household.Id));
            membership.Status = MembershipStatus.Active;
            await database.SaveChangesAsync();

            // An active household with the same name blocks restoration.
            var replacement = await CreateAsync(household.Name);
            Assert.Equal(HttpStatusCode.Conflict,
                await RestoreAsync(ownerClient, ownerToken, household.Id));

            using var rename = await ActionAsync(
                ownerClient, ownerToken, HttpMethod.Patch,
                $"/api/households/{replacement.Id}",
                new { Name = "Replacement Household" });
            Assert.Equal(HttpStatusCode.OK, rename.StatusCode);

            Assert.Equal(HttpStatusCode.OK,
                await RestoreAsync(ownerClient, ownerToken, household.Id));
            Assert.Equal(HttpStatusCode.NotFound,
                await RestoreAsync(ownerClient, ownerToken, household.Id));

            var restored = await otherClient.GetFromJsonAsync<HouseholdSummary>(
                $"/api/households/{household.Id}");
            Assert.NotNull(restored);
            Assert.Equal("Administrator", restored!.Role);
            Assert.Equal(household.Name, restored.Name);

            var restoredRecord = await database.Households.AsNoTracking()
                .SingleAsync(h => h.Id == household.Id);
            Assert.Null(restoredRecord.DeletedAtUtc);
            Assert.Null(restoredRecord.DeletedByUserId);

            // An expired deleted household remains stored but is not recoverable.
            var expired = await CreateAsync("Expired Household");
            await DeleteAsync(expired);
            await database.Households.Where(h => h.Id == expired.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(
                    h => h.DeletedAtUtc,
                    (DateTimeOffset?)DateTimeOffset.UtcNow.AddDays(-31)));

            var remaining = await ownerClient
                .GetFromJsonAsync<DeletedHouseholdSummary[]>("/api/households/deleted");
            Assert.Empty(remaining!);
            Assert.Equal(HttpStatusCode.Gone,
                await RestoreAsync(ownerClient, ownerToken, expired.Id));
            Assert.True(await database.Households.AnyAsync(
                h => h.Id == expired.Id && h.DeletedAtUtc != null));
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, otherEmail);
        }
    }

    private sealed record InvitationApiSummary(
        Guid Id, string? Email, string? PhoneNumber,
        DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc,
        string Status);

    private sealed record CreatedInvitationApiResponse(
        InvitationApiSummary Invitation, string Token);

    private static async Task<string> LoginForInvitationAsync(
        HttpClient client, string email)
    {
        using var response = await LoginAsync(
            client, email, TestPassword, await GetCsrfTokenAsync(client));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return await GetCsrfTokenAsync(client);
    }

    private static async Task<HttpResponseMessage> SendApiRequestAsync(
        HttpClient client, HttpMethod method, string path,
        string? csrfToken = null, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (csrfToken is not null)
        {
            request.Headers.Add("X-XSRF-TOKEN", csrfToken);
        }
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    private static async Task<HouseholdSummary> CreateInvitationTestHouseholdAsync(
        HttpClient client, string csrfToken, string name)
    {
        using var response = await SendApiRequestAsync(
            client, HttpMethod.Post, "/api/households",
            csrfToken, new { Name = name });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var household = await response.Content.ReadFromJsonAsync<HouseholdSummary>();
        Assert.NotNull(household);
        return household!;
    }

    private static async Task<CreatedInvitationApiResponse> CreateInvitationAsync(
        HttpClient client, string csrfToken, string path, object body)
    {
        using var response = await SendApiRequestAsync(
            client, HttpMethod.Post, path, csrfToken, body);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
        var result = await response.Content
            .ReadFromJsonAsync<CreatedInvitationApiResponse>();
        Assert.NotNull(result);
        Assert.NotNull(result!.Invitation);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", result.Token);
        Assert.Equal(32, Convert.FromBase64String(
            result.Token.Replace('-', '+').Replace('_', '/') + "=").Length);
        return result;
    }

    private static async Task<InvitationApiSummary[]> ListInvitationsAsync(
        HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
        var invitations = await response.Content.ReadFromJsonAsync<InvitationApiSummary[]>();
        Assert.NotNull(invitations);
        return invitations!;
    }

    private static string HashInvitationToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    [Fact]
    public async Task HouseholdInvitations_CreateListAndRevokeWithoutExposingStoredSecrets()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var ownerClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });
        var ownerEmail = await CreateTestUserAsync(factory);

        try
        {
            var token = await LoginForInvitationAsync(ownerClient, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                ownerClient, token, "Invitation Test Household");
            var otherHousehold = await CreateInvitationTestHouseholdAsync(
                ownerClient, token, "Separate Invitation Test Household");
            var path = $"/api/households/{household.Id}/invitations";
            var otherPath = $"/api/households/{otherHousehold.Id}/invitations";

            var email = await CreateInvitationAsync(ownerClient, token,
                path, new { Email = "Mixed.Case@Example.Test" });
            var phone = await CreateInvitationAsync(ownerClient, token,
                path, new { PhoneNumber = "+15551234567", LifetimeHours = 1 });
            var both = await CreateInvitationAsync(ownerClient, token,
                path, new
                {
                    Email = "both@example.test",
                    PhoneNumber = "+15551234568",
                    LifetimeHours = 168
                });

            Assert.Equal("MIXED.CASE@EXAMPLE.TEST",
                email.Invitation.Email?.ToUpperInvariant());
            Assert.Null(email.Invitation.PhoneNumber);
            Assert.Null(phone.Invitation.Email);
            Assert.Equal("+15551234567", phone.Invitation.PhoneNumber);
            Assert.Equal("BOTH@EXAMPLE.TEST", both.Invitation.Email?.ToUpperInvariant());
            Assert.Equal("+15551234568", both.Invitation.PhoneNumber);
            Assert.Equal(TimeSpan.FromHours(48),
                email.Invitation.ExpiresAtUtc - email.Invitation.CreatedAtUtc);
            Assert.Equal(TimeSpan.FromHours(1),
                phone.Invitation.ExpiresAtUtc - phone.Invitation.CreatedAtUtc);
            Assert.Equal(TimeSpan.FromHours(168),
                both.Invitation.ExpiresAtUtc - both.Invitation.CreatedAtUtc);

            var created = new[] { email, phone, both };
            Assert.Equal(created.Length, created.Select(item => item.Token).Distinct().Count());
            Assert.All(created, item => Assert.Equal("Pending", item.Invitation.Status));

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var owner = await database.Users.SingleAsync(user => user.Email == ownerEmail);
            var stored = await database.HouseholdInvitations.AsNoTracking()
                .Where(item => item.HouseholdId == household.Id)
                .ToListAsync();

            Assert.Equal(created.Length, stored.Count);
            foreach (var item in created)
            {
                var record = Assert.Single(stored, row => row.Id == item.Invitation.Id);
                Assert.Equal(HashInvitationToken(item.Token), record.TokenHash);
                Assert.NotEqual(item.Token, record.TokenHash);
                Assert.Equal(owner.Id, record.CreatedByUserId);
                Assert.Equal(item.Invitation.Email?.ToUpperInvariant(), record.NormalizedEmail);
                Assert.Equal(item.Invitation.PhoneNumber, record.PhoneNumber);
            }

            using var list = await ownerClient.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            Assert.True(list.Headers.CacheControl?.NoStore == true);
            var listed = await list.Content.ReadFromJsonAsync<InvitationApiSummary[]>();
            Assert.NotNull(listed);
            Assert.Equal(created.Length, listed!.Length);
            Assert.All(listed, item => Assert.Equal("Pending", item.Status));
            Assert.All(created, item =>
                Assert.Contains(listed, row => row.Id == item.Invitation.Id));

            var listJson = await list.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(listJson);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                Assert.DoesNotContain(item.EnumerateObject(), property =>
                    property.Name.Contains("token", StringComparison.OrdinalIgnoreCase)
                    || property.Name.Contains("hash", StringComparison.OrdinalIgnoreCase));
            }
            foreach (var item in created)
            {
                Assert.DoesNotContain(item.Token, listJson);
                Assert.DoesNotContain(HashInvitationToken(item.Token), listJson);
            }

            Assert.Empty(await ListInvitationsAsync(ownerClient, otherPath));
            var revokePath = $"{path}/{email.Invitation.Id}/revoke";

            using var crossHouseholdRevoke = await SendApiRequestAsync(
                ownerClient, HttpMethod.Post,
                $"{otherPath}/{email.Invitation.Id}/revoke", token);
            Assert.Equal(HttpStatusCode.NotFound, crossHouseholdRevoke.StatusCode);

            using var missingRevoke = await SendApiRequestAsync(
                ownerClient, HttpMethod.Post, $"{path}/{Guid.NewGuid()}/revoke", token);
            Assert.Equal(HttpStatusCode.NotFound, missingRevoke.StatusCode);

            using var unsafeRevoke = await SendApiRequestAsync(
                ownerClient, HttpMethod.Post, revokePath);
            Assert.Equal(HttpStatusCode.BadRequest, unsafeRevoke.StatusCode);

            using var revoked = await SendApiRequestAsync(
                ownerClient, HttpMethod.Post, revokePath, token);
            Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
            using var repeat = await SendApiRequestAsync(
                ownerClient, HttpMethod.Post, revokePath, token);
            Assert.Equal(HttpStatusCode.Conflict, repeat.StatusCode);

            var revokedRecord = await database.HouseholdInvitations.AsNoTracking()
                .SingleAsync(item => item.Id == email.Invitation.Id);
            Assert.NotNull(revokedRecord.RevokedAtUtc);
            Assert.Equal<Guid?>(owner.Id, revokedRecord.RevokedByUserId);
            Assert.Equal(HashInvitationToken(email.Token), revokedRecord.TokenHash);

            // Move the second invitation outside its valid lifetime while preserving
            // the invariant that its expiration is one hour after creation.
            var expiredCreatedAt = DateTimeOffset.UtcNow.AddHours(-3);
            await database.HouseholdInvitations
                .Where(item => item.Id == phone.Invitation.Id)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.CreatedAtUtc, expiredCreatedAt)
                    .SetProperty(item => item.ExpiresAtUtc, expiredCreatedAt.AddHours(1)));

            // Acceptance is not an API operation yet; seed a valid accepted record.
            await database.HouseholdInvitations
                .Where(item => item.Id == both.Invitation.Id)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.AcceptedAtUtc,
                        item => (DateTimeOffset?)item.CreatedAtUtc)
                    .SetProperty(item => item.AcceptedByUserId, (Guid?)owner.Id));

            var terminal = await ListInvitationsAsync(ownerClient, path);
            Assert.Equal("Revoked", Assert.Single(terminal,
                item => item.Id == email.Invitation.Id).Status);
            Assert.Equal("Expired", Assert.Single(terminal,
                item => item.Id == phone.Invitation.Id).Status);
            Assert.Equal("Accepted", Assert.Single(terminal,
                item => item.Id == both.Invitation.Id).Status);

            using var expiredRevoke = await SendApiRequestAsync(
                ownerClient, HttpMethod.Post, $"{path}/{phone.Invitation.Id}/revoke", token);
            using var acceptedRevoke = await SendApiRequestAsync(
                ownerClient, HttpMethod.Post, $"{path}/{both.Invitation.Id}/revoke", token);
            Assert.Equal(HttpStatusCode.Conflict, expiredRevoke.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, acceptedRevoke.StatusCode);
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
        }
    }

    [Fact]
    public async Task HouseholdInvitations_EnforceActiveOwnerOrAdministratorAccess()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var ownerClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });
        using var otherClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });
        var ownerEmail = await CreateTestUserAsync(factory);
        var otherEmail = await CreateTestUserAsync(factory);

        try
        {
            var ownerToken = await LoginForInvitationAsync(ownerClient, ownerEmail);
            var otherToken = await LoginForInvitationAsync(otherClient, otherEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                ownerClient, ownerToken, "Invitation Permissions Test Household");
            var path = $"/api/households/{household.Id}/invitations";

            var invitation = await CreateInvitationAsync(ownerClient, ownerToken,
                path, new { Email = "recipient@example.test" });

            async Task AssertAccessDeniedAsync(
                HttpClient client, string csrf, string invitationPath,
                Guid invitationId, HttpStatusCode expected)
            {
                using var list = await client.GetAsync(invitationPath);
                using var create = await SendApiRequestAsync(
                    client, HttpMethod.Post, invitationPath, csrf,
                    new { Email = "denied@example.test" });
                using var revoke = await SendApiRequestAsync(
                    client, HttpMethod.Post,
                    $"{invitationPath}/{invitationId}/revoke", csrf);

                Assert.Equal(expected, list.StatusCode);
                Assert.Equal(expected, create.StatusCode);
                Assert.Equal(expected, revoke.StatusCode);
            }

            await AssertAccessDeniedAsync(ownerClient, ownerToken,
                $"/api/households/{Guid.NewGuid()}/invitations",
                invitation.Invitation.Id, HttpStatusCode.NotFound);
            await AssertAccessDeniedAsync(otherClient, otherToken, path,
                invitation.Invitation.Id, HttpStatusCode.NotFound);

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var otherUser = await database.Users.SingleAsync(user => user.Email == otherEmail);
            var membership = new HouseholdMembership
            {
                HouseholdId = household.Id,
                UserId = otherUser.Id,
                Role = HouseholdRole.Member,
                Status = MembershipStatus.Active
            };
            database.HouseholdMemberships.Add(membership);
            await database.SaveChangesAsync();

            await AssertAccessDeniedAsync(otherClient, otherToken, path,
                invitation.Invitation.Id, HttpStatusCode.Forbidden);

            membership.Role = HouseholdRole.Administrator;
            await database.SaveChangesAsync();

            var visible = await ListInvitationsAsync(otherClient, path);
            Assert.Equal(invitation.Invitation.Id, Assert.Single(visible).Id);
            Assert.Equal("Pending", Assert.Single(visible).Status);

            var administratorInvitation = await CreateInvitationAsync(
                otherClient, otherToken, path, new { PhoneNumber = "+15551234567" });

            using var administratorRevoke = await SendApiRequestAsync(
                otherClient, HttpMethod.Post,
                $"{path}/{invitation.Invitation.Id}/revoke", otherToken);
            Assert.Equal(HttpStatusCode.NoContent, administratorRevoke.StatusCode);

            membership.Status = MembershipStatus.Revoked;
            await database.SaveChangesAsync();

            await AssertAccessDeniedAsync(otherClient, otherToken, path,
                administratorInvitation.Invitation.Id, HttpStatusCode.NotFound);

            var ownerVisible = await ListInvitationsAsync(ownerClient, path);
            Assert.Equal(2, ownerVisible.Length);
            Assert.Equal("Pending", Assert.Single(ownerVisible, row =>
                row.Id == administratorInvitation.Invitation.Id).Status);

            using var deletedHousehold = await SendApiRequestAsync(
                ownerClient, HttpMethod.Post, $"/api/households/{household.Id}/delete",
                ownerToken, new { ConfirmationName = household.Name });
            Assert.Equal(HttpStatusCode.NoContent, deletedHousehold.StatusCode);

            await AssertAccessDeniedAsync(ownerClient, ownerToken, path,
                administratorInvitation.Invitation.Id, HttpStatusCode.NotFound);
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, otherEmail);
        }
    }

    [Fact]
    public async Task HouseholdInvitations_RequireValidContactExpiryAndCsrf()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });
        var email = await CreateTestUserAsync(factory);

        try
        {
            var token = await LoginForInvitationAsync(client, email);
            var household = await CreateInvitationTestHouseholdAsync(
                client, token, "Invitation Validation Test Household");
            var path = $"/api/households/{household.Id}/invitations";
            var validBody = new { Email = "recipient@example.test" };

            using var missingCsrf = await SendApiRequestAsync(
                client, HttpMethod.Post, path, body: validBody);
            using var invalidCsrf = await SendApiRequestAsync(
                client, HttpMethod.Post, path, "invalid-token", validBody);
            Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, invalidCsrf.StatusCode);

            object[] invalidBodies =
            {
                new { },
                new { Email = "   " },
                new { Email = "not-an-email" },
                new { PhoneNumber = "15551234567" },
                new { PhoneNumber = "+015551234567" },
                new { Email = "recipient@example.test", PhoneNumber = "+1 5551234567" },
                new { Email = "not-an-email", PhoneNumber = "+15551234567" },
                new { Email = "recipient@example.test", LifetimeHours = 0 },
                new { Email = "recipient@example.test", LifetimeHours = 169 }
            };

            foreach (var body in invalidBodies)
            {
                using var response = await SendApiRequestAsync(
                    client, HttpMethod.Post, path, token, body);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }

            Assert.Empty(await ListInvitationsAsync(client, path));
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, email);
            await DeleteTestUserAsync(factory, email);
        }
    }

    private sealed class VerificationClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.FromUnixTimeSeconds(
            DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class VerificationDelivery : IContactVerificationDelivery
    {
        public List<(Guid Id, ContactVerificationChannel Channel, string Destination, string Secret)>
            Sent { get; } = new();

        public bool Fail { get; set; }

        public Task DeliverAsync(Guid challengeId, ContactVerificationChannel channel,
            string destination, string verificationSecret, CancellationToken cancellationToken = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("Fictional delivery failure.");
            }

            lock (Sent)
            {
                Sent.Add((challengeId, channel, destination, verificationSecret));
            }
            return Task.CompletedTask;
        }
    }

    private static async Task<Guid> SetTestContactsAsync(
        WebApplicationFactory<Program> factory, string email,
        bool emailConfirmed = false, string? phone = "+15551234567",
        bool phoneConfirmed = false)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await manager.FindByEmailAsync(email);
        Assert.NotNull(user);

        user.EmailConfirmed = emailConfirmed;
        user.PhoneNumber = phone;
        user.PhoneNumberConfirmed = phoneConfirmed;
        Assert.True((await manager.UpdateAsync(user)).Succeeded);
        return user.Id;
    }

    private static async Task<ContactChallengeIssueResult> IssueTestChallengeAsync(
        WebApplicationFactory<Program> factory, Guid userId, ContactVerificationChannel channel,
        VerificationDelivery delivery, VerificationClock clock)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var service = new ContactVerificationService(
            provider.GetRequiredService<RootedHearthsDbContext>(),
            provider.GetRequiredService<UserManager<ApplicationUser>>(),
            provider.GetRequiredService<ILookupNormalizer>(), delivery, clock);

        return await service.IssueAsync(userId, channel);
    }

    [Theory]
    [InlineData(ContactVerificationChannel.Email, 30)]
    [InlineData(ContactVerificationChannel.Phone, 5)]
    public async Task ContactVerification_IssuePersistsChallengeAndDeliversBoundToken(
        ContactVerificationChannel channel, int lifetimeMinutes)
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email);
            var clock = new VerificationClock();
            var delivery = new VerificationDelivery();
            var result = await IssueTestChallengeAsync(factory, userId, channel, delivery, clock);

            Assert.Equal(ContactChallengeIssueStatus.Issued, result.Status);
            Assert.NotNull(result.ChallengeId);
            Assert.Equal(clock.Now.AddMinutes(lifetimeMinutes), result.ExpiresAtUtc);

            var submitted = Assert.Single(delivery.Sent);
            Assert.Equal(result.ChallengeId, submitted.Id);
            Assert.Equal(channel, submitted.Channel);
            Assert.Equal(channel == ContactVerificationChannel.Email
                ? email : "+15551234567", submitted.Destination);
            Assert.False(string.IsNullOrWhiteSpace(submitted.Secret));

            if (channel == ContactVerificationChannel.Phone)
            {
                Assert.Matches("^[0-9]{6}$", submitted.Secret);
            }

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var stored = await database.ContactVerificationChallenges.AsNoTracking()
                .SingleAsync(item => item.UserId == userId);
            Assert.Equal(submitted.Id, stored.Id);
            Assert.Equal(channel, stored.Channel);
            Assert.Equal(channel == ContactVerificationChannel.Email
                ? email.ToUpperInvariant() : "+15551234567", stored.Destination);
            Assert.Equal(clock.Now, stored.CreatedAtUtc);
            Assert.Equal(clock.Now.AddMinutes(lifetimeMinutes), stored.ExpiresAtUtc);
            Assert.Equal(0, stored.FailedAttempts);
            Assert.Null(stored.ConsumedAtUtc);
            Assert.Null(stored.RevokedAtUtc);

            var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = await manager.FindByIdAsync(userId.ToString());
            Assert.NotNull(account);
            Assert.False(account.EmailConfirmed);
            Assert.False(account.PhoneNumberConfirmed);

            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stored.Destination)));
            var purpose = $"rooted-hearths:verify-current-contact:v1:{stored.Id:N}:{stored.Channel}:{hash}";
            var tokenProvider = channel == ContactVerificationChannel.Email
                ? TokenOptions.DefaultProvider : TokenOptions.DefaultPhoneProvider;

            Assert.True(await manager.VerifyUserTokenAsync(
                account, tokenProvider, purpose, submitted.Secret));

            if (channel == ContactVerificationChannel.Email)
            {
                Assert.False(await manager.VerifyUserTokenAsync(
                    account, tokenProvider, "different-purpose", submitted.Secret));
                Assert.DoesNotContain(submitted.Secret, result.ToString());
            }
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }

    [Fact]
    public async Task ContactVerification_CooldownRotatesChallengeAndKeepsChannelsIndependent()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email);
            var clock = new VerificationClock();
            var delivery = new VerificationDelivery();
            var first = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Email, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.Issued, first.Status);

            clock.Now = clock.Now.AddSeconds(59);
            var tooSoon = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Email, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.Cooldown, tooSoon.Status);
            Assert.Null(tooSoon.ChallengeId);
            Assert.Single(delivery.Sent);

            var phone = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Phone, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.Issued, phone.Status);

            clock.Now = clock.Now.AddSeconds(1);
            var replacement = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Email, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.Issued, replacement.Status);
            Assert.NotEqual(first.ChallengeId, replacement.ChallengeId);
            Assert.Equal(3, delivery.Sent.Count);

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var rows = await database.ContactVerificationChallenges.AsNoTracking()
                .Where(item => item.UserId == userId).ToListAsync();

            Assert.Equal(2, rows.Count);
            Assert.DoesNotContain(rows, item => item.Id == first.ChallengeId);
            Assert.Equal(replacement.ChallengeId, Assert.Single(rows,
                item => item.Channel == ContactVerificationChannel.Email).Id);
            Assert.Equal(phone.ChallengeId, Assert.Single(rows,
                item => item.Channel == ContactVerificationChannel.Phone).Id);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }

    [Fact]
    public async Task ContactVerification_RejectsMissingVerifiedAndMalformedContacts()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email,
                emailConfirmed: true, phone: null);
            var delivery = new VerificationDelivery();
            var clock = new VerificationClock();

            var verified = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Email, delivery, clock);
            var missingPhone = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Phone, delivery, clock);
            var missingUser = await IssueTestChallengeAsync(factory, Guid.NewGuid(),
                ContactVerificationChannel.Email, delivery, clock);
            var invalidChannel = await IssueTestChallengeAsync(factory, userId,
                (ContactVerificationChannel)99, delivery, clock);

            Assert.Equal(ContactChallengeIssueStatus.AlreadyVerified, verified.Status);
            Assert.Equal(ContactChallengeIssueStatus.InvalidContact, missingPhone.Status);
            Assert.Equal(ContactChallengeIssueStatus.NotFound, missingUser.Status);
            Assert.Equal(ContactChallengeIssueStatus.InvalidChannel, invalidChannel.Status);

            await SetTestContactsAsync(factory, email, phone: "+1 555 123 4567");
            var malformedPhone = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Phone, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.InvalidContact, malformedPhone.Status);
            Assert.Empty(delivery.Sent);

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            Assert.False(await database.ContactVerificationChallenges
                .AnyAsync(item => item.UserId == userId));
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }

    [Fact]
    public async Task ContactVerification_FailedDeliveryStillEnforcesCooldown()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email);
            var clock = new VerificationClock();
            var delivery = new VerificationDelivery { Fail = true };
            var failed = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Email, delivery, clock);

            Assert.Equal(ContactChallengeIssueStatus.DeliveryFailed, failed.Status);
            Assert.Null(failed.ChallengeId);
            Assert.Empty(delivery.Sent);

            delivery.Fail = false;
            var retry = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Email, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.Cooldown, retry.Status);

            clock.Now = clock.Now.AddSeconds(60);
            var replacement = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Email, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.Issued, replacement.Status);
            Assert.Single(delivery.Sent);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }

    [Fact]
    public async Task ContactVerification_ConcurrentIssuanceAllowsOnlyOneChallenge()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email);
            var clock = new VerificationClock();
            var delivery = new VerificationDelivery();

            var results = await Task.WhenAll(
                IssueTestChallengeAsync(factory, userId, ContactVerificationChannel.Email, delivery, clock),
                IssueTestChallengeAsync(factory, userId, ContactVerificationChannel.Email, delivery, clock));

            var issued = Assert.Single(results,
                item => item.Status == ContactChallengeIssueStatus.Issued);
            Assert.Single(results, item => item.Status == ContactChallengeIssueStatus.Cooldown);
            Assert.Equal(issued.ChallengeId, Assert.Single(delivery.Sent).Id);

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var row = await database.ContactVerificationChallenges.AsNoTracking()
                .SingleAsync(item => item.UserId == userId);
            Assert.Equal(issued.ChallengeId, row.Id);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }

    private static async Task<ContactChallengeConfirmStatus> ConfirmTestChallengeAsync(
        WebApplicationFactory<Program> factory, Guid userId, Guid challengeId,
        string? secret, VerificationClock clock)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var service = new ContactVerificationService(
            provider.GetRequiredService<RootedHearthsDbContext>(),
            provider.GetRequiredService<UserManager<ApplicationUser>>(),
            provider.GetRequiredService<ILookupNormalizer>(),
            new VerificationDelivery(), clock);

        return await service.ConfirmAsync(userId, challengeId, secret);
    }

    [Fact]
    public async Task ContactVerification_ConfirmsBothChannelsAndConsumesEachChallengeOnce()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email);
            var clock = new VerificationClock();
            var delivery = new VerificationDelivery();

            foreach (var channel in new[] { ContactVerificationChannel.Email, ContactVerificationChannel.Phone })
            {
                var issue = await IssueTestChallengeAsync(factory, userId, channel, delivery, clock);
                Assert.Equal(ContactChallengeIssueStatus.Issued, issue.Status);
            }

            foreach (var message in delivery.Sent)
            {
                var confirmed = await ConfirmTestChallengeAsync(
                    factory, userId, message.Id, message.Secret, clock);
                Assert.Equal(ContactChallengeConfirmStatus.Confirmed, confirmed);

                var replay = await ConfirmTestChallengeAsync(
                    factory, userId, message.Id, message.Secret, clock);
                Assert.Equal(ContactChallengeConfirmStatus.Unavailable, replay);
            }

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var user = await database.Users.SingleAsync(item => item.Id == userId);
            Assert.True(user.EmailConfirmed);
            Assert.True(user.PhoneNumberConfirmed);
            var rows = await database.ContactVerificationChallenges
                .Where(item => item.UserId == userId).ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.All(rows, row => Assert.Equal(clock.Now, row.ConsumedAtUtc));
            var events = await database.ContactVerificationAuditEvents
                .Where(item => item.UserId == userId).ToListAsync();
            Assert.Equal(4, events.Count);
            Assert.Equal(2, events.Count(item => item.Action == ContactVerificationAuditAction.ChallengeIssued));
            Assert.Equal(2, events.Count(item => item.Action == ContactVerificationAuditAction.ContactConfirmed));
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }

    [Theory]
    [InlineData(ContactVerificationChannel.Email, 30)]
    [InlineData(ContactVerificationChannel.Phone, 5)]
    public async Task ContactVerification_RejectsAChallengeAtItsExpiry(
        ContactVerificationChannel channel, int lifetime)
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email);
            var clock = new VerificationClock();
            var delivery = new VerificationDelivery();

            var issue = await IssueTestChallengeAsync(factory, userId, channel, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.Issued, issue.Status);
            var message = Assert.Single(delivery.Sent);
            clock.Now = clock.Now.AddMinutes(lifetime);

            Assert.Equal(ContactChallengeConfirmStatus.Unavailable,
                await ConfirmTestChallengeAsync(factory, userId, message.Id, message.Secret, clock));

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var stored = await database.ContactVerificationChallenges.SingleAsync(item => item.Id == message.Id);
            Assert.Null(stored.ConsumedAtUtc);
            Assert.Equal(0, stored.FailedAttempts);
            var user = await database.Users.SingleAsync(item => item.Id == userId);
            Assert.False(user.EmailConfirmed);
            Assert.False(user.PhoneNumberConfirmed);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }

    [Fact]
    public async Task ContactVerification_ExhaustedAttemptsRejectEvenTheCorrectCode()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email);
            var clock = new VerificationClock();
            var delivery = new VerificationDelivery();

            var issue = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Phone, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.Issued, issue.Status);
            var message = Assert.Single(delivery.Sent);

            // Malformed attempts cannot bypass enforcement.
            foreach (var invalid in new string?[] { null, "", "not-a-code", "1234567" })
            {
                Assert.Equal(ContactChallengeConfirmStatus.InvalidSecret,
                    await ConfirmTestChallengeAsync(factory, userId, message.Id, invalid, clock));
            }

            // A distinct well-formed code can coincidentally be valid in another
            // provider time step, so use a guaranteed malformed fifth attempt.
            Assert.Equal(ContactChallengeConfirmStatus.AttemptsExhausted,
                await ConfirmTestChallengeAsync(factory, userId, message.Id, "abcdef", clock));
            Assert.Equal(ContactChallengeConfirmStatus.AttemptsExhausted,
                await ConfirmTestChallengeAsync(factory, userId, message.Id, message.Secret, clock));

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var stored = await database.ContactVerificationChallenges.SingleAsync(item => item.Id == message.Id);
            Assert.Equal(5, stored.FailedAttempts);
            Assert.Null(stored.ConsumedAtUtc);
            var user = await database.Users.SingleAsync(item => item.Id == userId);
            Assert.False(user.PhoneNumberConfirmed);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }

    [Fact]
    public async Task ContactVerification_RejectsAnotherAccountAndSupersededEmailToken()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);
        var otherEmail = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email);
            var otherId = await SetTestContactsAsync(factory, otherEmail);
            var clock = new VerificationClock();
            var delivery = new VerificationDelivery();

            var issued = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Email, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.Issued, issued.Status);
            var first = Assert.Single(delivery.Sent);

            Assert.Equal(ContactChallengeConfirmStatus.NotFound,
                await ConfirmTestChallengeAsync(factory, otherId, first.Id, first.Secret, clock));

            clock.Now = clock.Now.AddSeconds(60);
            var replaced = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Email, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.Issued, replaced.Status);
            var second = delivery.Sent[1];

            Assert.Equal(ContactChallengeConfirmStatus.NotFound,
                await ConfirmTestChallengeAsync(factory, userId, first.Id, first.Secret, clock));
            Assert.Equal(ContactChallengeConfirmStatus.InvalidSecret,
                await ConfirmTestChallengeAsync(factory, userId, second.Id, first.Secret, clock));
            Assert.Equal(ContactChallengeConfirmStatus.Confirmed,
                await ConfirmTestChallengeAsync(factory, userId, second.Id, second.Secret, clock));

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var record = await database.ContactVerificationChallenges.SingleAsync(item => item.Id == second.Id);
            Assert.Equal(1, record.FailedAttempts);
            Assert.Equal(clock.Now, record.ConsumedAtUtc);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
            await DeleteTestUserAsync(factory, otherEmail);
        }
    }

    [Fact]
    public async Task ContactVerification_RejectsChangedContactAndSecurityStamp()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email);
            var clock = new VerificationClock();
            var delivery = new VerificationDelivery();

            foreach (var channel in new[] { ContactVerificationChannel.Email, ContactVerificationChannel.Phone })
            {
                var issued = await IssueTestChallengeAsync(factory, userId, channel, delivery, clock);
                Assert.Equal(ContactChallengeIssueStatus.Issued, issued.Status);
            }

            await SetTestContactsAsync(factory, email, phone: "+15551234568");
            var phoneMessage = Assert.Single(delivery.Sent, item => item.Channel == ContactVerificationChannel.Phone);
            Assert.Equal(ContactChallengeConfirmStatus.Unavailable,
                await ConfirmTestChallengeAsync(factory, userId, phoneMessage.Id, phoneMessage.Secret, clock));

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var user = await manager.FindByIdAsync(userId.ToString());
                Assert.NotNull(user);
                Assert.True((await manager.UpdateSecurityStampAsync(user)).Succeeded);
            }

            var emailMessage = Assert.Single(delivery.Sent, item => item.Channel == ContactVerificationChannel.Email);
            Assert.Equal(ContactChallengeConfirmStatus.InvalidSecret,
                await ConfirmTestChallengeAsync(factory, userId, emailMessage.Id, emailMessage.Secret, clock));

            await using var verifyScope = factory.Services.CreateAsyncScope();
            var database = verifyScope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var account = await database.Users.SingleAsync(item => item.Id == userId);
            Assert.False(account.EmailConfirmed);
            Assert.False(account.PhoneNumberConfirmed);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }

    [Fact]
    public async Task ContactVerification_ConcurrentConfirmationConsumesChallengeOnce()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email);
            var clock = new VerificationClock();
            var delivery = new VerificationDelivery();
            var issue = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Email, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.Issued, issue.Status);
            var message = Assert.Single(delivery.Sent);

            var results = await Task.WhenAll(
                ConfirmTestChallengeAsync(factory, userId, message.Id, message.Secret, clock),
                ConfirmTestChallengeAsync(factory, userId, message.Id, message.Secret, clock));

            Assert.Single(results, result => result == ContactChallengeConfirmStatus.Confirmed);
            Assert.Single(results, result => result == ContactChallengeConfirmStatus.Unavailable);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }

    [Fact]
    public async Task ContactVerification_ConcurrentAccountsCannotBothClaimSamePhoneThroughService()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);
        var otherEmail = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email);
            var otherId = await SetTestContactsAsync(factory, otherEmail);
            var clock = new VerificationClock();
            var delivery = new VerificationDelivery();

            foreach (var id in new[] { userId, otherId })
            {
                var result = await IssueTestChallengeAsync(factory, id,
                    ContactVerificationChannel.Phone, delivery, clock);
                Assert.Equal(ContactChallengeIssueStatus.Issued, result.Status);
            }

            var results = await Task.WhenAll(
                ConfirmTestChallengeAsync(factory, userId, delivery.Sent[0].Id, delivery.Sent[0].Secret, clock),
                ConfirmTestChallengeAsync(factory, otherId, delivery.Sent[1].Id, delivery.Sent[1].Secret, clock));

            Assert.Single(results, result => result == ContactChallengeConfirmStatus.Confirmed);
            Assert.Single(results, result => result == ContactChallengeConfirmStatus.ContactInUse);

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            Assert.Equal(1, await database.Users.CountAsync(item =>
                (item.Id == userId || item.Id == otherId) && item.PhoneNumberConfirmed));
            Assert.Equal(1, await database.ContactVerificationChallenges.CountAsync(item =>
                (item.UserId == userId || item.UserId == otherId) && item.ConsumedAtUtc != null));
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
            await DeleteTestUserAsync(factory, otherEmail);
        }
    }

    [Fact]
    public async Task ContactVerification_RevokedChallengeCannotVerify()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email);
            var clock = new VerificationClock();
            var delivery = new VerificationDelivery();
            var issue = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Email, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.Issued, issue.Status);
            var message = Assert.Single(delivery.Sent);

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                await database.ContactVerificationChallenges.Where(item => item.Id == message.Id)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(item => item.RevokedAtUtc, (DateTimeOffset?)clock.Now));
            }

            Assert.Equal(ContactChallengeConfirmStatus.Unavailable,
                await ConfirmTestChallengeAsync(factory, userId, message.Id, message.Secret, clock));

            await using var verifyScope = factory.Services.CreateAsyncScope();
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var account = await verifyDb.Users.SingleAsync(item => item.Id == userId);
            Assert.False(account.EmailConfirmed);
            var record = await verifyDb.ContactVerificationChallenges.SingleAsync(item => item.Id == message.Id);
            Assert.Null(record.ConsumedAtUtc);
            Assert.Equal(0, record.FailedAttempts);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }

    [Fact]
    public async Task ContactVerification_AccountIssuanceLimitPersistsAcrossResendsAndScopes()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email);
            var clock = new VerificationClock();
            clock.Now = new DateTimeOffset(clock.Now.Year, clock.Now.Month,
                clock.Now.Day, clock.Now.Hour, 0, 0, TimeSpan.Zero);
            var delivery = new VerificationDelivery();

            for (var i = 0; i < ContactVerificationRateLimit.MaximumIssuancesPerHour; i++)
            {
                var issued = await IssueTestChallengeAsync(factory, userId,
                    ContactVerificationChannel.Email, delivery, clock);
                Assert.Equal(ContactChallengeIssueStatus.Issued, issued.Status);
                clock.Now = clock.Now.AddSeconds(60);
            }

            var limited = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Email, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.RateLimited, limited.Status);
            Assert.Equal(5, delivery.Sent.Count);

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                var accountKey = userId.ToString("N");
                var destinationKey = Convert.ToHexString(SHA256.HashData(
                    Encoding.UTF8.GetBytes(email.ToUpperInvariant())));
                var rates = await database.ContactVerificationRateLimits.AsNoTracking()
                    .Where(item => item.Channel == ContactVerificationChannel.Email
                        && ((item.Scope == ContactVerificationLimitScope.Account && item.ScopeKey == accountKey)
                            || (item.Scope == ContactVerificationLimitScope.Destination && item.ScopeKey == destinationKey)))
                    .ToListAsync();
                Assert.Equal(2, rates.Count);
                Assert.All(rates, item => Assert.Equal(5, item.IssuedCount));
                Assert.Equal(5, await database.ContactVerificationAuditEvents.CountAsync(
                    item => item.UserId == userId
                        && item.Action == ContactVerificationAuditAction.ChallengeIssued));
            }

            clock.Now = clock.Now.AddMinutes(55);
            var nextHour = await IssueTestChallengeAsync(factory, userId,
                ContactVerificationChannel.Email, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.Issued, nextHour.Status);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }

    [Fact]
    public async Task ContactVerification_DestinationLimitAppliesAcrossAccounts()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);
        var otherEmail = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email);
            var otherId = await SetTestContactsAsync(factory, otherEmail);
            var clock = new VerificationClock();
            clock.Now = new DateTimeOffset(clock.Now.Year, clock.Now.Month,
                clock.Now.Day, clock.Now.Hour, 0, 0, TimeSpan.Zero);
            var delivery = new VerificationDelivery();

            for (var i = 0; i < 5; i++)
            {
                Assert.Equal(ContactChallengeIssueStatus.Issued,
                    (await IssueTestChallengeAsync(factory, userId,
                        ContactVerificationChannel.Phone, delivery, clock)).Status);
                clock.Now = clock.Now.AddSeconds(60);
            }

            Assert.Equal(ContactChallengeIssueStatus.RateLimited,
                (await IssueTestChallengeAsync(factory, otherId,
                    ContactVerificationChannel.Phone, delivery, clock)).Status);
            Assert.Equal(5, delivery.Sent.Count);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
            await DeleteTestUserAsync(factory, otherEmail);
        }
    }

    [Fact]
    public async Task ContactVerification_FailureBudgetSurvivesResendsAndAuditsAttempts()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var email = await CreateTestUserAsync(factory);

        try
        {
            var userId = await SetTestContactsAsync(factory, email);
            var clock = new VerificationClock();
            clock.Now = new DateTimeOffset(clock.Now.Year, clock.Now.Month,
                clock.Now.Day, clock.Now.Hour, 0, 0, TimeSpan.Zero);
            var delivery = new VerificationDelivery();

            for (var cycle = 0; cycle < 2; cycle++)
            {
                var issue = await IssueTestChallengeAsync(factory, userId,
                    ContactVerificationChannel.Phone, delivery, clock);
                Assert.Equal(ContactChallengeIssueStatus.Issued, issue.Status);
                var challenge = delivery.Sent[cycle];

                for (var attempt = 0; attempt < 5; attempt++)
                {
                    var status = await ConfirmTestChallengeAsync(
                        factory, userId, challenge.Id, "invalid", clock);
                    Assert.Equal(attempt == 4 ? ContactChallengeConfirmStatus.AttemptsExhausted
                        : ContactChallengeConfirmStatus.InvalidSecret, status);
                }

                clock.Now = clock.Now.AddSeconds(60);
            }

            Assert.Equal(ContactChallengeIssueStatus.RateLimited,
                (await IssueTestChallengeAsync(factory, userId,
                    ContactVerificationChannel.Phone, delivery, clock)).Status);

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var accountKey = userId.ToString("N");
            var accountRate = await database.ContactVerificationRateLimits.SingleAsync(item =>
                item.Scope == ContactVerificationLimitScope.Account
                && item.ScopeKey == accountKey
                && item.Channel == ContactVerificationChannel.Phone);
            Assert.Equal(10, accountRate.FailedCount);
            Assert.Equal(10, await database.ContactVerificationAuditEvents.CountAsync(item =>
                item.UserId == userId && item.Action == ContactVerificationAuditAction.FailedConfirmation));
            Assert.Equal(2, await database.ContactVerificationAuditEvents.CountAsync(item =>
                item.UserId == userId && item.Action == ContactVerificationAuditAction.ChallengeIssued));
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }

    [Fact]
    public async Task PendingRegistration_IdentityDeniesSignInEvenAfterBothContactsConfirmed()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        var email = $"pending-{Guid.NewGuid():N}@example.test";
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            await database.Database.MigrateAsync();
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                Id = Guid.NewGuid(),
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                PhoneNumber = "+15551234567",
                PhoneNumberConfirmed = true,
                DisplayName = "Pending Test Account",
                IsRegistrationPending = true
            };
            Assert.True((await manager.CreateAsync(user)).Succeeded);
            Assert.Null(user.PasswordHash);

            var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
            Assert.False(await signIn.CanSignInAsync(user));
        }

        try
        {
            using var login = await LoginAsync(client, email, TestPassword,
                await GetCsrfTokenAsync(client));
            Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);

            using var session = await client.GetAsync("/api/auth/session");
            Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
        }
    }

    private static async Task<RegistrationStartResult> BeginTestRegistrationAsync(
        WebApplicationFactory<Program> factory, string? token, string? email,
        string? phone, string? displayName = "Enrollment Test User")
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var service = new InvitationRegistrationService(
            provider.GetRequiredService<RootedHearthsDbContext>(),
            provider.GetRequiredService<UserManager<ApplicationUser>>(),
            provider.GetRequiredService<ILookupNormalizer>(), TimeProvider.System);
        return await service.BeginAsync(token, displayName, email, phone);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task InvitationRegistration_CreatesPendingAccountWithoutMembership(
        bool targetEmail, bool targetPhone)
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = $"enrollment-{Guid.NewGuid():N}@example.test";
        const string phone = "+12025550101";

        try
        {
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                client, csrf, "Registration Test Household");
            var path = $"/api/households/{household.Id}/invitations";
            var invitation = await CreateInvitationAsync(client, csrf, path,
                new { Email = targetEmail ? email.ToUpperInvariant() : null,
                    PhoneNumber = targetPhone ? phone : null, LifetimeHours = 1 });

            var result = await BeginTestRegistrationAsync(factory, invitation.Token,
                email, phone, "  Enrollment Test User  ");
            Assert.Equal(RegistrationStartStatus.Started, result.Status);
            var capability = Assert.IsType<RegistrationCapability>(result.Capability);
            Assert.Matches("^[A-Za-z0-9_-]{43}$", capability.Secret);
            Assert.NotEqual(invitation.Token, capability.Secret);
            Assert.DoesNotContain(capability.Secret, capability.ToString());
            Assert.DoesNotContain(capability.Secret, result.ToString());

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var user = await database.Users.SingleAsync(item => item.Email == email);
            Assert.True(user.IsRegistrationPending);
            Assert.False(user.EmailConfirmed);
            Assert.False(user.PhoneNumberConfirmed);
            Assert.Null(user.PasswordHash);
            Assert.Equal(phone, user.PhoneNumber);
            Assert.Equal("Enrollment Test User", user.DisplayName);

            var registration = await database.PendingRegistrations.SingleAsync(
                item => item.Id == capability.RegistrationId);
            Assert.Equal(user.Id, registration.UserId);
            Assert.Equal(invitation.Invitation.Id, registration.InvitationId);
            Assert.Equal(HouseholdInvitationService.HashToken(capability.Secret),
                registration.SessionTokenHash);
            Assert.Equal(registration.CreatedAtUtc.AddHours(24), registration.ExpiresAtUtc);
            Assert.Null(registration.CompletedAtUtc);
            Assert.Null(registration.CancelledAtUtc);

            var persistedInvitation = await database.HouseholdInvitations.SingleAsync(
                item => item.Id == registration.InvitationId);
            Assert.Equal(persistedInvitation.ExpiresAtUtc, capability.ExpiresAtUtc);
            Assert.Null(persistedInvitation.AcceptedAtUtc);
            Assert.Null(persistedInvitation.RevokedAtUtc);
            Assert.False(await database.HouseholdMemberships.AnyAsync(
                item => item.UserId == user.Id));

            var repeated = await BeginTestRegistrationAsync(factory, invitation.Token, email, phone);
            Assert.Equal(RegistrationStartStatus.Unavailable, repeated.Status);
            Assert.Null(repeated.Capability);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
        }
    }

    [Fact]
    public async Task InvitationRegistration_RejectsInvalidInputAndUnavailableInvitations()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = $"enrollment-{Guid.NewGuid():N}@example.test";
        var wrongEmail = $"wrong-{Guid.NewGuid():N}@example.test";
        const string phone = "+12025550102";

        try
        {
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                client, csrf, "Invalid Registration Test Household");
            var path = $"/api/households/{household.Id}/invitations";
            var invitation = await CreateInvitationAsync(client, csrf, path,
                new { Email = email, PhoneNumber = phone });

            foreach (var result in new[]
            {
                await BeginTestRegistrationAsync(factory, "invalid", email, phone),
                await BeginTestRegistrationAsync(factory, new string('A', 43), email, phone),
                await BeginTestRegistrationAsync(factory, invitation.Token, wrongEmail, phone),
                await BeginTestRegistrationAsync(factory, invitation.Token, email, "+12025550103"),
                await BeginTestRegistrationAsync(factory, invitation.Token, email, null),
                await BeginTestRegistrationAsync(factory, invitation.Token, null, phone),
                await BeginTestRegistrationAsync(factory, invitation.Token, email, "not-a-phone")
            })
            {
                Assert.NotEqual(RegistrationStartStatus.Started, result.Status);
                Assert.Null(result.Capability);
            }

            using var revoked = await SendApiRequestAsync(client, HttpMethod.Post,
                $"{path}/{invitation.Invitation.Id}/revoke", csrf);
            Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
            var denied = await BeginTestRegistrationAsync(factory, invitation.Token, email, phone);
            Assert.Equal(RegistrationStartStatus.Unavailable, denied.Status);
            Assert.Null(denied.Capability);

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            Assert.False(await database.Users.AnyAsync(user =>
                user.Email == email || user.Email == wrongEmail));
            Assert.False(await database.PendingRegistrations.AnyAsync(
                item => item.InvitationId == invitation.Invitation.Id));
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
            await DeleteTestUserAsync(factory, wrongEmail);
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
        }
    }

    [Theory]
    [InlineData("Expired")]
    [InlineData("Accepted")]
    [InlineData("IssuerRevoked")]
    [InlineData("HouseholdDeleted")]
    public async Task InvitationRegistration_RechecksCurrentInvitationAndIssuer(string state)
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = $"enrollment-{Guid.NewGuid():N}@example.test";

        try
        {
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                client, csrf, "Registration State Test");
            var invitation = await CreateInvitationAsync(client, csrf,
                $"/api/households/{household.Id}/invitations", new { Email = email });
            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var ownerId = await database.Users.Where(item => item.Email == ownerEmail)
                .Select(item => item.Id).SingleAsync();

            var row = database.HouseholdInvitations.Where(
                item => item.Id == invitation.Invitation.Id);

            switch (state)
            {
                case "Expired":
                    var createdAt = DateTimeOffset.UtcNow.AddHours(-49);
                    await row.ExecuteUpdateAsync(setters => setters
                        .SetProperty(item => item.CreatedAtUtc, createdAt)
                        .SetProperty(item => item.ExpiresAtUtc, createdAt.AddHours(48)));
                    break;
                case "Accepted":
                    await row.ExecuteUpdateAsync(setters => setters
                        .SetProperty(item => item.AcceptedAtUtc, item => (DateTimeOffset?)item.CreatedAtUtc)
                        .SetProperty(item => item.AcceptedByUserId, (Guid?)ownerId));
                    break;
                case "IssuerRevoked":
                    await database.HouseholdMemberships.Where(item =>
                        item.HouseholdId == household.Id && item.UserId == ownerId)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(item => item.Status, MembershipStatus.Revoked));
                    break;
                case "HouseholdDeleted":
                    using (var response = await SendApiRequestAsync(client, HttpMethod.Post,
                        $"/api/households/{household.Id}/delete", csrf,
                        new { ConfirmationName = household.Name }))
                    {
                        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
                    }
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(state));
            }

            var result = await BeginTestRegistrationAsync(factory, invitation.Token,
                email, "+12025550106");
            Assert.Equal(RegistrationStartStatus.Unavailable, result.Status);
            Assert.Null(result.Capability);
            Assert.False(await database.Users.AnyAsync(user => user.Email == email));
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
        }
    }

    [Fact]
    public async Task InvitationRegistration_ExistingAccountIsNotReplaced()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = await CreateTestUserAsync(factory);

        try
        {
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                client, csrf, "Existing Account Registration Test");
            var invitation = await CreateInvitationAsync(client, csrf,
                $"/api/households/{household.Id}/invitations", new { Email = email });

            var denied = await BeginTestRegistrationAsync(factory, invitation.Token,
                email, "+12025550104");
            Assert.Equal(RegistrationStartStatus.Unavailable, denied.Status);
            Assert.Null(denied.Capability);

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await database.Users.SingleAsync(item => item.Email == email);
            Assert.False(user.IsRegistrationPending);
            Assert.True(user.EmailConfirmed);
            Assert.True(await users.CheckPasswordAsync(user, TestPassword));
            Assert.False(await database.PendingRegistrations.AnyAsync(
                item => item.InvitationId == invitation.Invitation.Id));
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, email);
        }
    }

    [Fact]
    public async Task InvitationRegistration_ConcurrentStartsIssueOnlyOneCapability()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = $"enrollment-{Guid.NewGuid():N}@example.test";

        try
        {
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                client, csrf, "Concurrent Registration Test");
            var invitation = await CreateInvitationAsync(client, csrf,
                $"/api/households/{household.Id}/invitations", new { Email = email });
            var results = await Task.WhenAll(
                BeginTestRegistrationAsync(factory, invitation.Token, email, "+12025550105"),
                BeginTestRegistrationAsync(factory, invitation.Token, email, "+12025550105"));

            Assert.NotNull(Assert.Single(results,
                item => item.Status == RegistrationStartStatus.Started).Capability);
            Assert.Null(Assert.Single(results,
                item => item.Status == RegistrationStartStatus.Unavailable).Capability);

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            Assert.Equal(1, await database.PendingRegistrations.CountAsync(
                item => item.InvitationId == invitation.Invitation.Id));
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
        }
    }

    private static async Task<RegistrationSessionSnapshot?> ValidateTestRegistrationAsync(
        WebApplicationFactory<Program> factory, Guid registrationId, string? secret,
        TimeProvider? clock = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var service = new InvitationRegistrationService(
            provider.GetRequiredService<RootedHearthsDbContext>(),
            provider.GetRequiredService<UserManager<ApplicationUser>>(),
            provider.GetRequiredService<ILookupNormalizer>(), clock ?? TimeProvider.System);
        return await service.ValidateAsync(registrationId, secret);
    }

    [Fact]
    public async Task RegistrationSession_RequiresMatchingCapabilityAndReportsVerificationProgress()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = $"session-{Guid.NewGuid():N}@example.test";
        const string phone = "+12025550121";

        try
        {
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                client, csrf, "Session Validation Test");
            var invitation = await CreateInvitationAsync(client, csrf,
                $"/api/households/{household.Id}/invitations",
                new { Email = email, PhoneNumber = phone, LifetimeHours = 2 });
            var start = await BeginTestRegistrationAsync(factory, invitation.Token, email, phone);
            var capability = Assert.IsType<RegistrationCapability>(start.Capability);

            var snapshot = Assert.IsType<RegistrationSessionSnapshot>(
                await ValidateTestRegistrationAsync(factory, capability.RegistrationId, capability.Secret));
            Assert.Equal(capability.RegistrationId, snapshot.RegistrationId);
            Assert.Equal(capability.ExpiresAtUtc, snapshot.ExpiresAtUtc);
            Assert.False(snapshot.EmailConfirmed);
            Assert.False(snapshot.PhoneConfirmed);
            Assert.Equal(snapshot, await ValidateTestRegistrationAsync(
                factory, capability.RegistrationId, capability.Secret));

            foreach (var invalidSecret in new string?[]
                { null, "", "bad", new string('A', 43), invitation.Token, capability.Secret + "=" })
            {
                Assert.Null(await ValidateTestRegistrationAsync(
                    factory, capability.RegistrationId, invalidSecret));
            }

            Assert.Null(await ValidateTestRegistrationAsync(factory, Guid.Empty, capability.Secret));
            Assert.Null(await ValidateTestRegistrationAsync(factory, Guid.NewGuid(), capability.Secret));

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var user = await database.Users.SingleAsync(item => item.Email == email);
            Assert.Equal(user.Id, snapshot.UserId);

            // Simulate the result of the separate, already-tested verification service.
            // The session validator itself never confirms either contact.
            await database.Users.Where(item => item.Id == user.Id)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.EmailConfirmed, true)
                    .SetProperty(item => item.PhoneNumberConfirmed, true));

            var verified = Assert.IsType<RegistrationSessionSnapshot>(
                await ValidateTestRegistrationAsync(factory, capability.RegistrationId, capability.Secret));
            Assert.True(verified.EmailConfirmed);
            Assert.True(verified.PhoneConfirmed);
            Assert.Equal(snapshot.ExpiresAtUtc, verified.ExpiresAtUtc);

            var registration = await database.PendingRegistrations.AsNoTracking().SingleAsync(
                item => item.Id == capability.RegistrationId);
            Assert.Equal(HouseholdInvitationService.HashToken(capability.Secret), registration.SessionTokenHash);
            Assert.Null(registration.CompletedAtUtc);
            Assert.Null(registration.CancelledAtUtc);
            Assert.False(await database.HouseholdMemberships.AnyAsync(item => item.UserId == user.Id));
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
        }
    }

    [Theory]
    [InlineData("RegistrationExpired")]
    [InlineData("InvitationExpired")]
    [InlineData("InvitationRevoked")]
    [InlineData("InvitationAccepted")]
    [InlineData("Cancelled")]
    [InlineData("Completed")]
    [InlineData("IssuerRevoked")]
    [InlineData("HouseholdDeleted")]
    [InlineData("PhoneChanged")]
    [InlineData("EmailChanged")]
    [InlineData("AccountActivated")]
    [InlineData("BeforeRegistration")]
    public async Task RegistrationSession_RejectsUnavailableEnrollment(string state)
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = $"session-{Guid.NewGuid():N}@example.test";
        var otherEmail = $"changed-{Guid.NewGuid():N}@example.test";
        const string phone = "+12025550122";

        try
        {
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                client, csrf, "Session Invalid State Test");
            var path = $"/api/households/{household.Id}/invitations";
            var invitation = await CreateInvitationAsync(client, csrf, path,
                new { Email = email, PhoneNumber = phone,
                    LifetimeHours = state == "InvitationExpired" ? 1 : 48 });
            var start = await BeginTestRegistrationAsync(factory, invitation.Token, email, phone);
            var capability = Assert.IsType<RegistrationCapability>(start.Capability);

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var registration = await database.PendingRegistrations.AsNoTracking()
                .SingleAsync(item => item.Id == capability.RegistrationId);
            var ownerId = await database.Users.Where(item => item.Email == ownerEmail)
                .Select(item => item.Id).SingleAsync();
            var registrationRows = database.PendingRegistrations.Where(
                item => item.Id == registration.Id);
            var userRows = database.Users.Where(item => item.Id == registration.UserId);
            var clock = new VerificationClock { Now = DateTimeOffset.UtcNow };

            Assert.NotNull(await ValidateTestRegistrationAsync(
                factory, capability.RegistrationId, capability.Secret, clock));

            switch (state)
            {
                case "RegistrationExpired":
                    clock.Now = registration.ExpiresAtUtc;
                    break;
                case "InvitationExpired":
                    clock.Now = capability.ExpiresAtUtc;
                    Assert.True(clock.Now < registration.ExpiresAtUtc);
                    break;
                case "BeforeRegistration":
                    clock.Now = registration.CreatedAtUtc.AddSeconds(-1);
                    break;
                case "InvitationRevoked":
                    using (var response = await SendApiRequestAsync(client, HttpMethod.Post,
                        $"{path}/{invitation.Invitation.Id}/revoke", csrf))
                    {
                        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
                    }
                    break;
                case "InvitationAccepted":
                    await database.HouseholdInvitations.Where(item => item.Id == invitation.Invitation.Id)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(item => item.AcceptedAtUtc, item => (DateTimeOffset?)item.CreatedAtUtc)
                            .SetProperty(item => item.AcceptedByUserId, (Guid?)ownerId));
                    break;
                case "Cancelled":
                    await registrationRows.ExecuteUpdateAsync(setters => setters
                        .SetProperty(item => item.CancelledAtUtc, (DateTimeOffset?)registration.CreatedAtUtc)
                        .SetProperty(item => item.SessionTokenHash, (string?)null));
                    break;
                case "Completed":
                    await registrationRows.ExecuteUpdateAsync(setters => setters
                        .SetProperty(item => item.CompletedAtUtc, (DateTimeOffset?)registration.CreatedAtUtc)
                        .SetProperty(item => item.SessionTokenHash, (string?)null));
                    break;
                case "IssuerRevoked":
                    await database.HouseholdMemberships.Where(item =>
                        item.HouseholdId == household.Id && item.UserId == ownerId)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(
                            item => item.Status, MembershipStatus.Revoked));
                    break;
                case "HouseholdDeleted":
                    using (var response = await SendApiRequestAsync(client, HttpMethod.Post,
                        $"/api/households/{household.Id}/delete", csrf,
                        new { ConfirmationName = household.Name }))
                    {
                        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
                    }
                    break;
                case "PhoneChanged":
                    await userRows.ExecuteUpdateAsync(setters => setters
                        .SetProperty(item => item.PhoneNumber, "+12025550123"));
                    break;
                case "EmailChanged":
                    await userRows.ExecuteUpdateAsync(setters => setters
                        .SetProperty(item => item.Email, otherEmail)
                        .SetProperty(item => item.NormalizedEmail, otherEmail.ToUpperInvariant()));
                    break;
                case "AccountActivated":
                    await userRows.ExecuteUpdateAsync(setters => setters
                        .SetProperty(item => item.IsRegistrationPending, false));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(state));
            }

            Assert.Null(await ValidateTestRegistrationAsync(
                factory, capability.RegistrationId, capability.Secret, clock));
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
            await DeleteTestUserAsync(factory, otherEmail);
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
        }
    }


    private static async Task<ContactChallengeIssueResult> IssueEnrollmentChallengeAsync(
        WebApplicationFactory<Program> factory, Guid registrationId, string? registrationSecret,
        ContactVerificationChannel channel, VerificationDelivery delivery, VerificationClock clock)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var service = new ContactVerificationService(
            provider.GetRequiredService<RootedHearthsDbContext>(),
            provider.GetRequiredService<UserManager<ApplicationUser>>(),
            provider.GetRequiredService<ILookupNormalizer>(), delivery, clock);
        return await service.IssueForRegistrationAsync(registrationId, registrationSecret, channel);
    }

    private static async Task<ContactChallengeConfirmStatus> ConfirmEnrollmentChallengeAsync(
        WebApplicationFactory<Program> factory, Guid registrationId, string? registrationSecret,
        Guid challengeId, string? code, VerificationClock clock)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var service = new ContactVerificationService(
            provider.GetRequiredService<RootedHearthsDbContext>(),
            provider.GetRequiredService<UserManager<ApplicationUser>>(),
            provider.GetRequiredService<ILookupNormalizer>(), new VerificationDelivery(), clock);
        return await service.ConfirmForRegistrationAsync(
            registrationId, registrationSecret, challengeId, code);
    }

    [Fact]
    public async Task EnrollmentVerification_BothChannelsRequireCapabilityAndDoNotActivateAccount()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = $"enrollment-verification-{Guid.NewGuid():N}@example.test";
        var otherEmail = $"enrollment-verification-{Guid.NewGuid():N}@example.test";
        const string phone = "+12025550131";
        var delivery = new VerificationDelivery();

        try
        {
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                client, csrf, "Enrollment Verification Test");
            var path = $"/api/households/{household.Id}/invitations";
            var invite = await CreateInvitationAsync(client, csrf, path,
                new { Email = email, PhoneNumber = phone });
            var anotherInvite = await CreateInvitationAsync(client, csrf, path,
                new { Email = otherEmail, PhoneNumber = "+12025550132" });

            var capability = Assert.IsType<RegistrationCapability>(
                (await BeginTestRegistrationAsync(factory, invite.Token, email, phone)).Capability);
            var other = Assert.IsType<RegistrationCapability>(
                (await BeginTestRegistrationAsync(factory, anotherInvite.Token,
                    otherEmail, "+12025550132")).Capability);
            var clock = new VerificationClock { Now = DateTimeOffset.UtcNow };
            var snapshot = Assert.IsType<RegistrationSessionSnapshot>(
                await ValidateTestRegistrationAsync(factory, capability.RegistrationId, capability.Secret));

            foreach (var channel in new[] { ContactVerificationChannel.Email, ContactVerificationChannel.Phone })
            {
                Assert.Equal(ContactChallengeIssueStatus.NotFound,
                    (await IssueTestChallengeAsync(factory, snapshot.UserId, channel, delivery, clock)).Status);

                Assert.Equal(ContactChallengeIssueStatus.NotFound,
                    (await IssueEnrollmentChallengeAsync(factory, capability.RegistrationId,
                        other.Secret, channel, delivery, clock)).Status);
                Assert.Equal(ContactChallengeIssueStatus.NotFound,
                    (await IssueEnrollmentChallengeAsync(factory, capability.RegistrationId,
                        invite.Token, channel, delivery, clock)).Status);

                var issued = await IssueEnrollmentChallengeAsync(factory, capability.RegistrationId,
                    capability.Secret, channel, delivery, clock);
                Assert.Equal(ContactChallengeIssueStatus.Issued, issued.Status);
                var message = Assert.Single(delivery.Sent, item => item.Channel == channel);
                Assert.Equal(issued.ChallengeId, message.Id);
                Assert.Equal(channel == ContactVerificationChannel.Email ? email : phone,
                    message.Destination);

                Assert.Equal(ContactChallengeConfirmStatus.NotFound,
                    await ConfirmTestChallengeAsync(factory, snapshot.UserId, message.Id, message.Secret, clock));
                Assert.Equal(ContactChallengeConfirmStatus.NotFound,
                    await ConfirmEnrollmentChallengeAsync(factory, capability.RegistrationId,
                        other.Secret, message.Id, message.Secret, clock));
                Assert.Equal(ContactChallengeConfirmStatus.NotFound,
                    await ConfirmEnrollmentChallengeAsync(factory, other.RegistrationId,
                        other.Secret, message.Id, message.Secret, clock));

                await using (var scope = factory.Services.CreateAsyncScope())
                {
                    var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                    var challenge = await database.ContactVerificationChallenges.AsNoTracking()
                        .SingleAsync(item => item.Id == message.Id);
                    Assert.Equal(0, challenge.FailedAttempts);
                    Assert.Null(challenge.ConsumedAtUtc);
                }

                Assert.Equal(ContactChallengeConfirmStatus.Confirmed,
                    await ConfirmEnrollmentChallengeAsync(factory, capability.RegistrationId,
                        capability.Secret, message.Id, message.Secret, clock));
                Assert.Equal(ContactChallengeConfirmStatus.Unavailable,
                    await ConfirmEnrollmentChallengeAsync(factory, capability.RegistrationId,
                        capability.Secret, message.Id, message.Secret, clock));
            }

            Assert.Equal(2, delivery.Sent.Count);
            var verified = Assert.IsType<RegistrationSessionSnapshot>(
                await ValidateTestRegistrationAsync(factory, capability.RegistrationId, capability.Secret));
            Assert.True(verified.EmailConfirmed);
            Assert.True(verified.PhoneConfirmed);

            await using var finalScope = factory.Services.CreateAsyncScope();
            var db = finalScope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var user = await db.Users.SingleAsync(item => item.Id == snapshot.UserId);
            Assert.True(user.IsRegistrationPending);
            Assert.Null(user.PasswordHash);
            Assert.False(await db.HouseholdMemberships.AnyAsync(item => item.UserId == user.Id));
            var signIn = finalScope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
            Assert.False(await signIn.CanSignInAsync(user));
            Assert.Equal(2, await db.ContactVerificationAuditEvents.CountAsync(item =>
                item.UserId == user.Id && item.Action == ContactVerificationAuditAction.ContactConfirmed));
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
            await DeleteTestUserAsync(factory, otherEmail);
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
        }
    }

    [Theory]
    [InlineData("Revoked")]
    [InlineData("Expired")]
    [InlineData("Cancelled")]
    [InlineData("IssuerRevoked")]
    public async Task EnrollmentVerification_InvalidatedSessionCannotIssueOrConsumeChallenge(string state)
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = $"enrollment-verification-{Guid.NewGuid():N}@example.test";
        const string phone = "+12025550133";
        var delivery = new VerificationDelivery();

        try
        {
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                client, csrf, "Enrollment Verification Invalidation Test");
            var path = $"/api/households/{household.Id}/invitations";
            var invite = await CreateInvitationAsync(client, csrf, path,
                new { Email = email, LifetimeHours = 1 });
            var capability = Assert.IsType<RegistrationCapability>(
                (await BeginTestRegistrationAsync(factory, invite.Token, email, phone)).Capability);
            var clock = new VerificationClock
            {
                Now = state == "Expired" ? capability.ExpiresAtUtc.AddMinutes(-1) : DateTimeOffset.UtcNow
            };
            var issued = await IssueEnrollmentChallengeAsync(factory, capability.RegistrationId,
                capability.Secret, ContactVerificationChannel.Email, delivery, clock);
            Assert.Equal(ContactChallengeIssueStatus.Issued, issued.Status);
            var message = Assert.Single(delivery.Sent);

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var registration = await database.PendingRegistrations.AsNoTracking()
                .SingleAsync(item => item.Id == capability.RegistrationId);

            switch (state)
            {
                case "Revoked":
                    using (var response = await SendApiRequestAsync(client, HttpMethod.Post,
                        $"{path}/{invite.Invitation.Id}/revoke", csrf))
                    {
                        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
                    }
                    break;
                case "Expired":
                    Assert.Equal(capability.ExpiresAtUtc, issued.ExpiresAtUtc);
                    clock.Now = capability.ExpiresAtUtc;
                    break;
                case "Cancelled":
                    await database.PendingRegistrations.Where(item => item.Id == registration.Id)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(item => item.CancelledAtUtc, (DateTimeOffset?)registration.CreatedAtUtc)
                            .SetProperty(item => item.SessionTokenHash, (string?)null));
                    break;
                case "IssuerRevoked":
                    var ownerId = await database.Users.Where(item => item.Email == ownerEmail)
                        .Select(item => item.Id).SingleAsync();
                    await database.HouseholdMemberships.Where(item =>
                        item.HouseholdId == household.Id && item.UserId == ownerId)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(
                            item => item.Status, MembershipStatus.Revoked));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(state));
            }

            Assert.Equal(ContactChallengeIssueStatus.NotFound,
                (await IssueEnrollmentChallengeAsync(factory, capability.RegistrationId,
                    capability.Secret, ContactVerificationChannel.Phone, delivery, clock)).Status);
            Assert.Equal(ContactChallengeConfirmStatus.NotFound,
                await ConfirmEnrollmentChallengeAsync(factory, capability.RegistrationId,
                    capability.Secret, message.Id, message.Secret, clock));
            Assert.Single(delivery.Sent);

            var challenge = await database.ContactVerificationChallenges.AsNoTracking()
                .SingleAsync(item => item.Id == message.Id);
            Assert.Null(challenge.ConsumedAtUtc);
            Assert.Equal(0, challenge.FailedAttempts);
            var user = await database.Users.AsNoTracking()
                .SingleAsync(item => item.Id == registration.UserId);
            Assert.False(user.EmailConfirmed);
            Assert.False(user.PhoneNumberConfirmed);
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
        }
    }


    private static async Task<bool> PurgeTestRegistrationAsync(
        WebApplicationFactory<Program> factory, Guid registrationId, VerificationClock clock)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
        return await new RegistrationCleanupService(database, clock).PurgeAsync(registrationId);
    }

    [Fact]
    public async Task RegistrationCleanup_ConcurrentExpiryReleasesAccountAndPreservesInvitationAndBudgets()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = $"cleanup-{Guid.NewGuid():N}@example.test";
        const string phone = "+12025550141";
        Guid? abandonedUserId = null;

        try
        {
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                client, csrf, "Registration Cleanup Test");
            var invitation = await CreateInvitationAsync(client, csrf,
                $"/api/households/{household.Id}/invitations", new { Email = email });
            var capability = Assert.IsType<RegistrationCapability>(
                (await BeginTestRegistrationAsync(factory, invitation.Token, email, phone)).Capability);

            var clock = new VerificationClock { Now = DateTimeOffset.UtcNow };
            var delivery = new VerificationDelivery();
            Assert.Equal(ContactChallengeIssueStatus.Issued,
                (await IssueEnrollmentChallengeAsync(factory, capability.RegistrationId,
                    capability.Secret, ContactVerificationChannel.Email, delivery, clock)).Status);
            var message = Assert.Single(delivery.Sent);
            Assert.Equal(ContactChallengeConfirmStatus.Confirmed,
                await ConfirmEnrollmentChallengeAsync(factory, capability.RegistrationId,
                    capability.Secret, message.Id, message.Secret, clock));

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var registration = await database.PendingRegistrations.AsNoTracking()
                .SingleAsync(item => item.Id == capability.RegistrationId);
            abandonedUserId = registration.UserId;
            var accountKey = registration.UserId.ToString("N");
            var destinationKey = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(email.ToUpperInvariant())));

            clock.Now = registration.ExpiresAtUtc.AddTicks(-10);
            Assert.False(await PurgeTestRegistrationAsync(factory, registration.Id, clock));

            clock.Now = registration.ExpiresAtUtc;
            var results = await Task.WhenAll(
                PurgeTestRegistrationAsync(factory, registration.Id, clock),
                PurgeTestRegistrationAsync(factory, registration.Id, clock));
            Assert.Single(results, result => result);
            Assert.Single(results, result => !result);
            Assert.False(await PurgeTestRegistrationAsync(factory, registration.Id, clock));

            Assert.False(await database.Users.AnyAsync(item => item.Id == registration.UserId));
            Assert.False(await database.PendingRegistrations.AnyAsync(item => item.Id == registration.Id));
            Assert.False(await database.ContactVerificationChallenges.AnyAsync(
                item => item.UserId == registration.UserId));
            Assert.False(await database.ContactVerificationAuditEvents.AnyAsync(
                item => item.UserId == registration.UserId));

            var preserved = await database.HouseholdInvitations.AsNoTracking()
                .SingleAsync(item => item.Id == invitation.Invitation.Id);
            Assert.Null(preserved.AcceptedAtUtc);
            Assert.Null(preserved.RevokedAtUtc);
            Assert.True(preserved.ExpiresAtUtc > clock.Now);
            Assert.True(await database.Households.AnyAsync(item => item.Id == household.Id));
            Assert.True(await database.Users.AnyAsync(item => item.Email == ownerEmail));
            Assert.Equal(2, await database.ContactVerificationRateLimits.CountAsync(item =>
                item.Channel == ContactVerificationChannel.Email
                && ((item.Scope == ContactVerificationLimitScope.Account && item.ScopeKey == accountKey)
                    || (item.Scope == ContactVerificationLimitScope.Destination && item.ScopeKey == destinationKey))
                && item.IssuedCount == 1));

            // Retry with the same invitation and contacts once the abandoned
            // account's reservations have been released.
            var provider = scope.ServiceProvider;
            var registrations = new InvitationRegistrationService(database,
                provider.GetRequiredService<UserManager<ApplicationUser>>(),
                provider.GetRequiredService<ILookupNormalizer>(), clock);
            var retry = await registrations.BeginAsync(invitation.Token, "Retry Test", email, phone);
            Assert.Equal(RegistrationStartStatus.Started, retry.Status);
            var fresh = Assert.IsType<RegistrationCapability>(retry.Capability);
            Assert.NotEqual(capability.RegistrationId, fresh.RegistrationId);
            Assert.NotEqual(capability.Secret, fresh.Secret);
            Assert.Null(await ValidateTestRegistrationAsync(
                factory, capability.RegistrationId, capability.Secret, clock));
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);

            // The cleanup operation deliberately does not remove rate-limit rows.
            // Remove this test fixture's old account key and destination key only.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                var accountKey = abandonedUserId?.ToString("N");
                var destinationKey = Convert.ToHexString(
                    SHA256.HashData(Encoding.UTF8.GetBytes(email.ToUpperInvariant())));
                await database.ContactVerificationRateLimits.Where(item =>
                    (item.Scope == ContactVerificationLimitScope.Account && item.ScopeKey == accountKey)
                    || (item.Scope == ContactVerificationLimitScope.Destination && item.ScopeKey == destinationKey))
                    .ExecuteDeleteAsync();
            }

            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
        }
    }

    [Theory]
    [InlineData("Cancelled", true)]
    [InlineData("Revoked", true)]
    [InlineData("InvitationExpired", true)]
    [InlineData("ActiveAccount", false)]
    [InlineData("Completed", false)]
    [InlineData("HasMembership", false)]
    [InlineData("Live", false)]
    public async Task RegistrationCleanup_OnlyRemovesEligiblePendingAccounts(
        string state, bool expectedRemoved)
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = $"cleanup-{Guid.NewGuid():N}@example.test";

        try
        {
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                client, csrf, "Cleanup Eligibility Test");
            var path = $"/api/households/{household.Id}/invitations";
            var invite = await CreateInvitationAsync(client, csrf, path,
                new { Email = email, LifetimeHours = state == "InvitationExpired" ? 1 : 48 });
            var capability = Assert.IsType<RegistrationCapability>(
                (await BeginTestRegistrationAsync(factory, invite.Token, email, "+12025550142")).Capability);

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var registration = await database.PendingRegistrations.AsNoTracking()
                .SingleAsync(item => item.Id == capability.RegistrationId);
            var registrations = database.PendingRegistrations.Where(item => item.Id == registration.Id);
            var clock = new VerificationClock { Now = DateTimeOffset.UtcNow };

            switch (state)
            {
                case "Cancelled":
                    await registrations.ExecuteUpdateAsync(setters => setters
                        .SetProperty(item => item.CancelledAtUtc, (DateTimeOffset?)registration.CreatedAtUtc)
                        .SetProperty(item => item.SessionTokenHash, (string?)null));
                    break;
                case "Revoked":
                    using (var response = await SendApiRequestAsync(client, HttpMethod.Post,
                        $"{path}/{invite.Invitation.Id}/revoke", csrf))
                    {
                        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
                    }
                    break;
                case "InvitationExpired":
                    clock.Now = capability.ExpiresAtUtc;
                    Assert.True(clock.Now < registration.ExpiresAtUtc);
                    break;
                case "ActiveAccount":
                    await database.Users.Where(item => item.Id == registration.UserId)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(
                            item => item.IsRegistrationPending, false));
                    clock.Now = registration.ExpiresAtUtc;
                    break;
                case "Completed":
                    await registrations.ExecuteUpdateAsync(setters => setters
                        .SetProperty(item => item.CompletedAtUtc, (DateTimeOffset?)registration.CreatedAtUtc)
                        .SetProperty(item => item.SessionTokenHash, (string?)null));
                    clock.Now = registration.ExpiresAtUtc;
                    break;
                case "HasMembership":
                    database.HouseholdMemberships.Add(new HouseholdMembership
                    {
                        HouseholdId = household.Id,
                        UserId = registration.UserId,
                        Role = HouseholdRole.Member,
                        Status = MembershipStatus.Active
                    });
                    await database.SaveChangesAsync();
                    clock.Now = registration.ExpiresAtUtc;
                    break;
                case "Live":
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(state));
            }

            if (state == "Cancelled")
            {
                var maintenance = new RegistrationCleanupService(database, clock);
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                    () => maintenance.PurgeEligibleAsync(0));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                    () => maintenance.PurgeEligibleAsync(RegistrationCleanupService.MaximumBatchSize + 1));
                Assert.InRange(await maintenance.PurgeEligibleAsync(),
                    1, RegistrationCleanupService.MaximumBatchSize);
            }
            else
            {
                Assert.Equal(expectedRemoved,
                    await PurgeTestRegistrationAsync(factory, registration.Id, clock));
            }
            Assert.Equal(!expectedRemoved, await database.Users.AnyAsync(
                item => item.Id == registration.UserId));
            Assert.Equal(!expectedRemoved, await database.PendingRegistrations.AnyAsync(
                item => item.Id == registration.Id));
            Assert.True(await database.HouseholdInvitations.AnyAsync(item => item.Id == invite.Invitation.Id));
            Assert.True(await database.Households.AnyAsync(item => item.Id == household.Id));

            Assert.False(await PurgeTestRegistrationAsync(factory, Guid.Empty, clock));
            Assert.False(await PurgeTestRegistrationAsync(factory, Guid.NewGuid(), clock));
        }
        finally
        {
            // Remove the deliberately inconsistent test membership before the
            // fixture user, and the registration before its invitation.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                var fixtureUsers = database.Users.Where(item => item.Email == email)
                    .Select(item => item.Id);
                await database.HouseholdMemberships.Where(item => fixtureUsers.Contains(item.UserId))
                    .ExecuteDeleteAsync();
            }
            await DeleteTestUserAsync(factory, email);
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
        }
    }


    private static async Task<RegistrationActivationStatus> ActivateTestRegistrationAsync(
        WebApplicationFactory<Program> factory, Guid registrationId, string? secret,
        string? password, TimeProvider? clock = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var service = new InvitationRegistrationService(
            provider.GetRequiredService<RootedHearthsDbContext>(),
            provider.GetRequiredService<UserManager<ApplicationUser>>(),
            provider.GetRequiredService<ILookupNormalizer>(), clock ?? TimeProvider.System);
        return await service.ActivateAsync(registrationId, secret, password);
    }

    [Fact]
    public async Task RegistrationActivation_RequiresBothProofsAndPasswordPolicyThenAllowsLogin()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var ownerClient = factory.CreateClient();
        using var newClient = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = $"activation-{Guid.NewGuid():N}@example.test";
        const string phone = "+12025550151";
        const string password = "Fictional Enrollment Password 2026";

        try
        {
            var csrf = await LoginForInvitationAsync(ownerClient, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(ownerClient, csrf, "Account Activation Test");
            var invitation = await CreateInvitationAsync(ownerClient, csrf,
                $"/api/households/{household.Id}/invitations", new { Email = email, PhoneNumber = phone });
            var capability = Assert.IsType<RegistrationCapability>(
                (await BeginTestRegistrationAsync(factory, invitation.Token, email, phone)).Capability);

            Assert.Equal(RegistrationActivationStatus.Unavailable,
                await ActivateTestRegistrationAsync(factory, capability.RegistrationId,
                    invitation.Token, password));
            Assert.Equal(RegistrationActivationStatus.VerificationRequired,
                await ActivateTestRegistrationAsync(factory, capability.RegistrationId,
                    capability.Secret, password));

            var clock = new VerificationClock { Now = DateTimeOffset.UtcNow };
            var delivery = new VerificationDelivery();

            foreach (var channel in new[] { ContactVerificationChannel.Email, ContactVerificationChannel.Phone })
            {
                var issued = await IssueEnrollmentChallengeAsync(factory, capability.RegistrationId,
                    capability.Secret, channel, delivery, clock);
                Assert.Equal(ContactChallengeIssueStatus.Issued, issued.Status);
                var message = Assert.Single(delivery.Sent, item => item.Channel == channel);
                Assert.Equal(ContactChallengeConfirmStatus.Confirmed,
                    await ConfirmEnrollmentChallengeAsync(factory, capability.RegistrationId,
                        capability.Secret, message.Id, message.Secret, clock));

                if (channel == ContactVerificationChannel.Email)
                {
                    Assert.Equal(RegistrationActivationStatus.VerificationRequired,
                        await ActivateTestRegistrationAsync(factory, capability.RegistrationId,
                            capability.Secret, password));
                }
            }

            foreach (var invalidPassword in new string?[] { null, "", "TooShort", new string('x', 129) })
            {
                Assert.Equal(RegistrationActivationStatus.InvalidPassword,
                    await ActivateTestRegistrationAsync(factory, capability.RegistrationId,
                        capability.Secret, invalidPassword));
            }

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var before = await database.Users.AsNoTracking().SingleAsync(item => item.Email == email);
            Assert.True(before.IsRegistrationPending);
            Assert.Null(before.PasswordHash);
            Assert.NotNull(await ValidateTestRegistrationAsync(factory, capability.RegistrationId, capability.Secret));

            Assert.Equal(RegistrationActivationStatus.Activated,
                await ActivateTestRegistrationAsync(factory, capability.RegistrationId,
                    capability.Secret, password));
            Assert.Equal(RegistrationActivationStatus.Unavailable,
                await ActivateTestRegistrationAsync(factory, capability.RegistrationId,
                    capability.Secret, "Different Fictional Password 2026"));
            Assert.Null(await ValidateTestRegistrationAsync(factory, capability.RegistrationId, capability.Secret));

            var after = await database.Users.AsNoTracking().SingleAsync(item => item.Id == before.Id);
            Assert.False(after.IsRegistrationPending);
            Assert.True(after.EmailConfirmed);
            Assert.True(after.PhoneNumberConfirmed);
            Assert.NotNull(after.PasswordHash);
            Assert.NotEqual(password, after.PasswordHash);
            Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);

            var registration = await database.PendingRegistrations.AsNoTracking()
                .SingleAsync(item => item.Id == capability.RegistrationId);
            Assert.NotNull(registration.CompletedAtUtc);
            Assert.Null(registration.CancelledAtUtc);
            Assert.Null(registration.SessionTokenHash);
            Assert.False(await database.HouseholdMemberships.AnyAsync(item => item.UserId == after.Id));

            var persistedInvite = await database.HouseholdInvitations.AsNoTracking()
                .SingleAsync(item => item.Id == invitation.Invitation.Id);
            Assert.Null(persistedInvite.AcceptedAtUtc);
            Assert.Null(persistedInvite.RevokedAtUtc);

            using var login = await LoginAsync(newClient, email, password, await GetCsrfTokenAsync(newClient));
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
            using var currentSession = await newClient.GetAsync("/api/auth/session");
            Assert.Equal(HttpStatusCode.OK, currentSession.StatusCode);

            using var households = await newClient.GetAsync("/api/households");
            Assert.Equal(HttpStatusCode.OK, households.StatusCode);
            Assert.Empty((await households.Content.ReadFromJsonAsync<HouseholdSummary[]>())!);

            var cleanupClock = new VerificationClock { Now = registration.ExpiresAtUtc };
            Assert.False(await PurgeTestRegistrationAsync(factory, registration.Id, cleanupClock));
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
        }
    }

    [Fact]
    public async Task RegistrationActivation_ConcurrentAttemptsSetOnlyOnePassword()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = $"activation-{Guid.NewGuid():N}@example.test";
        const string phone = "+12025550152";

        try
        {
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(client, csrf, "Concurrent Activation Test");
            var invitation = await CreateInvitationAsync(client, csrf,
                $"/api/households/{household.Id}/invitations", new { Email = email });
            var capability = Assert.IsType<RegistrationCapability>(
                (await BeginTestRegistrationAsync(factory, invitation.Token, email, phone)).Capability);
            // Seed verification state for a focused activation race test; the
            // previous test exercises both actual verification challenges.
            await SetTestContactsAsync(factory, email, true, phone, true);
            var passwords = new[] { "Fictional Password One 2026", "Fictional Password Two 2026" };
            var outcomes = await Task.WhenAll(passwords.Select(password =>
                ActivateTestRegistrationAsync(factory, capability.RegistrationId, capability.Secret, password)));

            Assert.Single(outcomes, status => status == RegistrationActivationStatus.Activated);
            Assert.Single(outcomes, status => status == RegistrationActivationStatus.Unavailable);

            await using var scope = factory.Services.CreateAsyncScope();
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = await manager.FindByEmailAsync(email);
            Assert.NotNull(account);
            Assert.False(account.IsRegistrationPending);
            var winningIndex = Array.IndexOf(outcomes, RegistrationActivationStatus.Activated);
            Assert.True(await manager.CheckPasswordAsync(account, passwords[winningIndex]));
            Assert.False(await manager.CheckPasswordAsync(account, passwords[1 - winningIndex]));
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
        }
    }

    private sealed class ActivationExpiryClock(DateTimeOffset before, DateTimeOffset expiry) : TimeProvider
    {
        private int reads;
        public override DateTimeOffset GetUtcNow() =>
            Interlocked.Increment(ref reads) == 1 ? before : expiry;
    }

    [Theory]
    [InlineData("Expired")]
    [InlineData("ExpiresDuringActivation")]
    [InlineData("Revoked")]
    [InlineData("IssuerRevoked")]
    [InlineData("Cancelled")]
    public async Task RegistrationActivation_DoesNotActivateInvalidatedVerifiedAccount(string state)
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = $"activation-{Guid.NewGuid():N}@example.test";
        const string phone = "+12025550153";

        try
        {
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(client, csrf, "Invalid Activation Test");
            var path = $"/api/households/{household.Id}/invitations";
            var invite = await CreateInvitationAsync(client, csrf, path,
                new { Email = email, LifetimeHours = 1 });
            var capability = Assert.IsType<RegistrationCapability>(
                (await BeginTestRegistrationAsync(factory, invite.Token, email, phone)).Capability);
            await SetTestContactsAsync(factory, email, true, phone, true);
            var clock = new VerificationClock { Now = DateTimeOffset.UtcNow };
            TimeProvider activationClock = clock;

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var registration = await database.PendingRegistrations.AsNoTracking()
                .SingleAsync(item => item.Id == capability.RegistrationId);

            switch (state)
            {
                case "Expired":
                    clock.Now = capability.ExpiresAtUtc;
                    break;
                case "ExpiresDuringActivation":
                    // First read authorizes the session; the next read after
                    // Identity writes the password observes expiry, forcing rollback.
                    activationClock = new ActivationExpiryClock(
                        clock.Now, capability.ExpiresAtUtc);
                    break;
                case "Revoked":
                    using (var response = await SendApiRequestAsync(client, HttpMethod.Post,
                        $"{path}/{invite.Invitation.Id}/revoke", csrf))
                    {
                        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
                    }
                    break;
                case "IssuerRevoked":
                    var ownerId = await database.Users.Where(item => item.Email == ownerEmail)
                        .Select(item => item.Id).SingleAsync();
                    await database.HouseholdMemberships.Where(item =>
                        item.HouseholdId == household.Id && item.UserId == ownerId)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(
                            item => item.Status, MembershipStatus.Revoked));
                    break;
                case "Cancelled":
                    await database.PendingRegistrations.Where(item => item.Id == registration.Id)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(item => item.CancelledAtUtc, (DateTimeOffset?)registration.CreatedAtUtc)
                            .SetProperty(item => item.SessionTokenHash, (string?)null));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(state));
            }

            Assert.Equal(RegistrationActivationStatus.Unavailable,
                await ActivateTestRegistrationAsync(factory, capability.RegistrationId,
                    capability.Secret, "Fictional Activation Password 2026", activationClock));
            var account = await database.Users.AsNoTracking()
                .SingleAsync(item => item.Id == registration.UserId);
            Assert.True(account.IsRegistrationPending);
            Assert.Null(account.PasswordHash);
            var afterRegistration = await database.PendingRegistrations.AsNoTracking()
                .SingleAsync(item => item.Id == registration.Id);
            Assert.Null(afterRegistration.CompletedAtUtc);
            if (state == "ExpiresDuringActivation")
            {
                Assert.Equal(registration.SessionTokenHash, afterRegistration.SessionTokenHash);
                Assert.NotNull(await ValidateTestRegistrationAsync(
                    factory, capability.RegistrationId, capability.Secret, clock));
            }
            Assert.False(await database.HouseholdMemberships.AnyAsync(item => item.UserId == account.Id));
        }
        finally
        {
            await DeleteTestUserAsync(factory, email);
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
        }
    }


    private static async Task<InvitationAcceptanceResult> AcceptTestInvitationAsync(
        WebApplicationFactory<Program> factory, Guid userId, string? token)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var service = new HouseholdInvitationService(
            provider.GetRequiredService<RootedHearthsDbContext>(),
            provider.GetRequiredService<ILookupNormalizer>());
        return await service.AcceptAsync(userId, token);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task InvitationAcceptance_RequiresVerifiedTargetsAndCreatesOnlyMember(
        bool targetEmail, bool targetPhone)
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = await CreateTestUserAsync(factory);
        var otherEmail = await CreateTestUserAsync(factory);
        const string phone = "+12025550161";

        try
        {
            var userId = await SetTestContactsAsync(factory, email, true, phone, true);
            var otherId = await SetTestContactsAsync(factory, otherEmail, true, "+12025550162", true);
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(client, csrf, "Invitation Acceptance Test");
            var invite = await CreateInvitationAsync(client, csrf,
                $"/api/households/{household.Id}/invitations",
                new { Email = targetEmail ? email.ToUpperInvariant() : null,
                    PhoneNumber = targetPhone ? phone : null });

            var wrongRecipient = await AcceptTestInvitationAsync(factory, otherId, invite.Token);
            Assert.Equal(InvitationAcceptanceStatus.Unavailable, wrongRecipient.Status);
            Assert.Null(wrongRecipient.Household);
            Assert.Equal(InvitationAcceptanceStatus.Unavailable,
                (await AcceptTestInvitationAsync(factory, userId, "not-a-token")).Status);

            // Two attempts race for the same invitation. Only one may create
            // membership and record acceptance.
            var results = await Task.WhenAll(
                AcceptTestInvitationAsync(factory, userId, invite.Token),
                AcceptTestInvitationAsync(factory, userId, invite.Token));
            var accepted = Assert.Single(results, item => item.Status == InvitationAcceptanceStatus.Accepted);
            Assert.Null(Assert.Single(results,
                item => item.Status == InvitationAcceptanceStatus.Unavailable).Household);
            Assert.NotNull(accepted.Household);
            Assert.Equal(household.Id, accepted.Household.Id);
            Assert.Equal("Member", accepted.Household.Role);

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var member = await database.HouseholdMemberships.AsNoTracking()
                .SingleAsync(item => item.UserId == userId && item.HouseholdId == household.Id);
            Assert.Equal(HouseholdRole.Member, member.Role);
            Assert.Equal(MembershipStatus.Active, member.Status);
            var persisted = await database.HouseholdInvitations.AsNoTracking()
                .SingleAsync(item => item.Id == invite.Invitation.Id);
            Assert.Equal<Guid?>(userId, persisted.AcceptedByUserId);
            Assert.Equal<DateTimeOffset?>(member.JoinedAtUtc, persisted.AcceptedAtUtc);
            Assert.Null(persisted.RevokedAtUtc);
            Assert.False(await database.HouseholdMemberships.AnyAsync(item =>
                item.UserId == otherId && item.HouseholdId == household.Id));

            using var recipientClient = factory.CreateClient();
            await LoginForInvitationAsync(recipientClient, email);
            var listed = await recipientClient.GetFromJsonAsync<HouseholdSummary[]>("/api/households");
            Assert.NotNull(listed);
            Assert.Equal(household.Id, Assert.Single(listed).Id);
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, email);
            await DeleteTestUserAsync(factory, otherEmail);
        }
    }

    [Theory]
    [InlineData("UnverifiedPhone", InvitationAcceptanceStatus.Unavailable)]
    [InlineData("UnverifiedEmail", InvitationAcceptanceStatus.Unavailable)]
    [InlineData("OneContactMismatch", InvitationAcceptanceStatus.Unavailable)]
    [InlineData("Expired", InvitationAcceptanceStatus.Unavailable)]
    [InlineData("Revoked", InvitationAcceptanceStatus.Unavailable)]
    [InlineData("IssuerRevoked", InvitationAcceptanceStatus.Unavailable)]
    [InlineData("HouseholdDeleted", InvitationAcceptanceStatus.Unavailable)]
    [InlineData("ActiveMembership", InvitationAcceptanceStatus.MembershipExists)]
    [InlineData("RevokedMembership", InvitationAcceptanceStatus.MembershipExists)]
    [InlineData("InactiveMembership", InvitationAcceptanceStatus.MembershipExists)]
    [InlineData("DuplicateName", InvitationAcceptanceStatus.DuplicateName)]
    public async Task InvitationAcceptance_RejectsInvalidStateWithoutConsumingInvite(
        string state, InvitationAcceptanceStatus expected)
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = await CreateTestUserAsync(factory);
        const string phone = "+12025550163";

        try
        {
            var recipientId = await SetTestContactsAsync(factory, email,
                state != "UnverifiedEmail", phone, state != "UnverifiedPhone");
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(client, csrf, "Acceptance State %_ Test");
            var path = $"/api/households/{household.Id}/invitations";
            var invite = await CreateInvitationAsync(client, csrf, path,
                new { Email = email, PhoneNumber = state == "OneContactMismatch" ? "+12025550164" : phone });

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var ownerId = await database.Users.Where(item => item.Email == ownerEmail)
                .Select(item => item.Id).SingleAsync();
            MembershipStatus? existingStatus = null;

            switch (state)
            {
                case "Expired":
                    var created = DateTimeOffset.UtcNow.AddHours(-49);
                    await database.HouseholdInvitations.Where(item => item.Id == invite.Invitation.Id)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(item => item.CreatedAtUtc, created)
                            .SetProperty(item => item.ExpiresAtUtc, created.AddHours(48)));
                    break;
                case "Revoked":
                    using (var response = await SendApiRequestAsync(client, HttpMethod.Post,
                        $"{path}/{invite.Invitation.Id}/revoke", csrf))
                    {
                        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
                    }
                    break;
                case "IssuerRevoked":
                    await database.HouseholdMemberships.Where(item =>
                        item.HouseholdId == household.Id && item.UserId == ownerId)
                        .ExecuteUpdateAsync(setters => setters.SetProperty(
                            item => item.Status, MembershipStatus.Revoked));
                    break;
                case "HouseholdDeleted":
                    using (var response = await SendApiRequestAsync(client, HttpMethod.Post,
                        $"/api/households/{household.Id}/delete", csrf,
                        new { ConfirmationName = household.Name }))
                    {
                        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
                    }
                    break;
                case "ActiveMembership":
                case "RevokedMembership":
                case "InactiveMembership":
                    existingStatus = state == "ActiveMembership" ? MembershipStatus.Active
                        : state == "RevokedMembership" ? MembershipStatus.Revoked : MembershipStatus.Inactive;
                    database.HouseholdMemberships.Add(new HouseholdMembership
                    {
                        HouseholdId = household.Id,
                        UserId = recipientId,
                        Role = HouseholdRole.Administrator,
                        Status = existingStatus.Value
                    });
                    await database.SaveChangesAsync();
                    break;
                case "DuplicateName":
                    var householdService = new HouseholdService(database);
                    Assert.NotNull(await householdService.CreateAsync(recipientId, household.Name.ToUpperInvariant()));
                    break;
                case "UnverifiedEmail":
                case "UnverifiedPhone":
                case "OneContactMismatch":
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(state));
            }

            var result = await AcceptTestInvitationAsync(factory, recipientId, invite.Token);
            Assert.Equal(expected, result.Status);
            Assert.Null(result.Household);
            var record = await database.HouseholdInvitations.AsNoTracking()
                .SingleAsync(item => item.Id == invite.Invitation.Id);
            Assert.Null(record.AcceptedAtUtc);
            Assert.Null(record.AcceptedByUserId);

            var existing = await database.HouseholdMemberships.AsNoTracking().SingleOrDefaultAsync(
                item => item.HouseholdId == household.Id && item.UserId == recipientId);
            if (existingStatus is not null)
            {
                Assert.NotNull(existing);
                Assert.Equal(existingStatus.Value, existing.Status);
                Assert.Equal(HouseholdRole.Administrator, existing.Role);
            }
            else
            {
                Assert.Null(existing);
            }
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestHouseholdsAsync(factory, email);
            await DeleteTestUserAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, email);
        }
    }

    [Fact]
    public async Task InvitationAcceptance_PendingAccountMustActivateFirst()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var client = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = $"invite-activation-{Guid.NewGuid():N}@example.test";
        const string phone = "+12025550165";

        try
        {
            var csrf = await LoginForInvitationAsync(client, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(client, csrf, "Activated Recipient Test");
            var invite = await CreateInvitationAsync(client, csrf,
                $"/api/households/{household.Id}/invitations", new { Email = email, PhoneNumber = phone });
            var capability = Assert.IsType<RegistrationCapability>(
                (await BeginTestRegistrationAsync(factory, invite.Token, email, phone)).Capability);
            var userId = await SetTestContactsAsync(factory, email, true, phone, true);

            Assert.Equal(InvitationAcceptanceStatus.Unavailable,
                (await AcceptTestInvitationAsync(factory, userId, invite.Token)).Status);
            Assert.Equal(RegistrationActivationStatus.Activated,
                await ActivateTestRegistrationAsync(factory, capability.RegistrationId, capability.Secret,
                    "Fictional Invitation Password 2026"));
            Assert.Equal(InvitationAcceptanceStatus.Unavailable,
                (await AcceptTestInvitationAsync(factory, userId, capability.Secret)).Status);
            var accepted = await AcceptTestInvitationAsync(factory, userId, invite.Token);
            Assert.Equal(InvitationAcceptanceStatus.Accepted, accepted.Status);
            Assert.Equal("Member", accepted.Household?.Role);
        }
        finally
        {
            // Acceptance references the recipient, while the completed
            // registration references the invitation. Remove that fixture row
            // first, then the household and users in FK-safe order.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                var users = database.Users.Where(item => item.Email == email).Select(item => item.Id);
                await database.PendingRegistrations.Where(item => users.Contains(item.UserId))
                    .ExecuteDeleteAsync();
            }
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, email);
            await DeleteTestUserAsync(factory, ownerEmail);
        }
    }


    private static WebApplicationFactory<Program> CreateEnrollmentApiFactory(
        WebApplicationFactory<Program> factory, bool enabled, VerificationDelivery? delivery)
    {
        return factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Registration:Enabled"] = enabled.ToString()
                }));
            if (delivery is not null)
            {
                builder.ConfigureServices(services =>
                    services.AddSingleton<IContactVerificationDelivery>(delivery));
            }
        });
    }

    private sealed record EnrollmentStatusApiResponse(
        bool EmailConfirmed, bool PhoneConfirmed, DateTimeOffset ExpiresAtUtc);
    private sealed record EnrollmentChallengeApiResponse(Guid ChallengeId, DateTimeOffset ExpiresAtUtc);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task RegistrationApi_FailsClosedUnlessEnabledAndDeliveryConfigured(
        bool enabled, bool hasDelivery)
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var delivery = hasDelivery ? new VerificationDelivery() : null;
        using var api = CreateEnrollmentApiFactory(factory, enabled, delivery);
        using var ownerClient = api.CreateClient();
        using var client = api.CreateClient();
        var ownerEmail = await CreateTestUserAsync(api);
        var email = $"api-enrollment-{Guid.NewGuid():N}@example.test";

        try
        {
            var ownerCsrf = await LoginForInvitationAsync(ownerClient, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                ownerClient, ownerCsrf, "Disabled Enrollment Test");
            var invite = await CreateInvitationAsync(ownerClient, ownerCsrf,
                $"/api/households/{household.Id}/invitations", new { Email = email });
            using var response = await SendApiRequestAsync(client, HttpMethod.Post,
                "/api/registration/start", await GetCsrfTokenAsync(client),
                new { InvitationToken = invite.Token, DisplayName = "Enrollment Test",
                    Email = email, PhoneNumber = "+12025550171" });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore == true);
            Assert.False(response.Headers.TryGetValues("Set-Cookie", out _));

            await using var scope = api.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            Assert.False(await database.Users.AnyAsync(item => item.Email == email));
        }
        finally
        {
            await DeleteTestUserAsync(api, email);
            await DeleteTestHouseholdsAsync(api, ownerEmail);
            await DeleteTestUserAsync(api, ownerEmail);
        }
    }

    [Fact]
    public async Task RegistrationApi_EnrollmentCookieAndCsrfSeparateRegistrationFromLogin()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        var delivery = new VerificationDelivery();
        using var api = CreateEnrollmentApiFactory(factory, true, delivery);
        using var ownerClient = api.CreateClient();
        using var client = api.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true
        });
        using var unrelatedClient = api.CreateClient();
        var ownerEmail = await CreateTestUserAsync(api);
        var email = $"api-enrollment-{Guid.NewGuid():N}@example.test";
        const string phone = "+12025550172";
        const string password = "Fictional Enrollment API Password 2026";

        try
        {
            var ownerCsrf = await LoginForInvitationAsync(ownerClient, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                ownerClient, ownerCsrf, "Enrollment API Test");
            var invite = await CreateInvitationAsync(ownerClient, ownerCsrf,
                $"/api/households/{household.Id}/invitations", new { Email = email, PhoneNumber = phone });
            var body = new { InvitationToken = invite.Token, DisplayName = "Enrollment API Test",
                Email = email, PhoneNumber = phone };
            var csrf = await GetCsrfTokenAsync(client);

            using var missingCsrf = await SendApiRequestAsync(client, HttpMethod.Post,
                "/api/registration/start", body: body);
            Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
            using var started = await SendApiRequestAsync(client, HttpMethod.Post,
                "/api/registration/start", csrf, body);
            Assert.Equal(HttpStatusCode.Created, started.StatusCode);
            Assert.True(started.Headers.CacheControl?.NoStore == true);
            var cookieHeader = Assert.Single(started.Headers.GetValues("Set-Cookie"),
                value => value.StartsWith(RegistrationEndpoints.DevelopmentCookieName + "=",
                    StringComparison.Ordinal));
            Assert.Contains("httponly", cookieHeader, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("samesite=strict", cookieHeader, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("path=/", cookieHeader, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("secure", cookieHeader, StringComparison.OrdinalIgnoreCase);
            var cookieValue = cookieHeader.Split(';')[0].Split('=', 2)[1];
            Assert.Matches("^[0-9a-f]{32}[.][A-Za-z0-9_-]{43}$", cookieValue);
            var startJson = await started.Content.ReadAsStringAsync();
            Assert.DoesNotContain(cookieValue, startJson);
            Assert.DoesNotContain(cookieValue[33..], startJson);
            Assert.DoesNotContain(invite.Token, startJson);
            var status = await started.Content.ReadFromJsonAsync<EnrollmentStatusApiResponse>();
            Assert.NotNull(status);
            Assert.False(status.EmailConfirmed);
            Assert.False(status.PhoneConfirmed);

            using var repeat = await SendApiRequestAsync(client, HttpMethod.Post,
                "/api/registration/start", csrf, body);
            Assert.Equal(HttpStatusCode.Conflict, repeat.StatusCode);
            using var noLogin = await client.GetAsync("/api/auth/session");
            Assert.Equal(HttpStatusCode.Unauthorized, noLogin.StatusCode);
            using var noHouseholds = await client.GetAsync("/api/households");
            Assert.Equal(HttpStatusCode.Unauthorized, noHouseholds.StatusCode);
            using var otherSession = await unrelatedClient.GetAsync("/api/registration/session");
            Assert.Equal(HttpStatusCode.Unauthorized, otherSession.StatusCode);

            using var premature = await SendApiRequestAsync(client, HttpMethod.Post,
                "/api/registration/activate", csrf, new { Password = password });
            Assert.Equal(HttpStatusCode.Conflict, premature.StatusCode);

            foreach (var channel in new[] { "Email", "Phone" })
            {
                using var issue = await SendApiRequestAsync(client, HttpMethod.Post,
                    "/api/registration/verification/issue", csrf, new { Channel = channel });
                Assert.Equal(HttpStatusCode.OK, issue.StatusCode);
                var challenge = await issue.Content.ReadFromJsonAsync<EnrollmentChallengeApiResponse>();
                Assert.NotNull(challenge);
                var message = Assert.Single(delivery.Sent, item => item.Id == challenge.ChallengeId);
                using (var json = JsonDocument.Parse(await issue.Content.ReadAsStringAsync()))
                {
                    Assert.Equal(2, json.RootElement.EnumerateObject().Count());
                    Assert.True(json.RootElement.TryGetProperty("challengeId", out _));
                    Assert.True(json.RootElement.TryGetProperty("expiresAtUtc", out _));
                }

                using var noCookie = await SendApiRequestAsync(unrelatedClient, HttpMethod.Post,
                    "/api/registration/verification/confirm", await GetCsrfTokenAsync(unrelatedClient),
                    new { challenge.ChallengeId, Code = message.Secret });
                Assert.Equal(HttpStatusCode.Unauthorized, noCookie.StatusCode);
                using var missingToken = await SendApiRequestAsync(client, HttpMethod.Post,
                    "/api/registration/verification/confirm", body: new { challenge.ChallengeId, Code = message.Secret });
                Assert.Equal(HttpStatusCode.BadRequest, missingToken.StatusCode);
                using var confirmed = await SendApiRequestAsync(client, HttpMethod.Post,
                    "/api/registration/verification/confirm", csrf,
                    new { challenge.ChallengeId, Code = message.Secret });
                Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
            }

            var verified = await client.GetFromJsonAsync<EnrollmentStatusApiResponse>("/api/registration/session");
            Assert.NotNull(verified);
            Assert.True(verified.EmailConfirmed);
            Assert.True(verified.PhoneConfirmed);
            using var activated = await SendApiRequestAsync(client, HttpMethod.Post,
                "/api/registration/activate", csrf, new { Password = password });
            Assert.Equal(HttpStatusCode.NoContent, activated.StatusCode);
            Assert.Contains(activated.Headers.GetValues("Set-Cookie"), value =>
                value.StartsWith(RegistrationEndpoints.DevelopmentCookieName + "=;", StringComparison.Ordinal));
            using var ended = await client.GetAsync("/api/registration/session");
            Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
            using var stillAnonymous = await client.GetAsync("/api/auth/session");
            Assert.Equal(HttpStatusCode.Unauthorized, stillAnonymous.StatusCode);

            using var login = await LoginAsync(client, email, password, await GetCsrfTokenAsync(client));
            Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
            using var accepted = await SendApiRequestAsync(client, HttpMethod.Post,
                "/api/household-invitations/accept", await GetCsrfTokenAsync(client), new { Token = invite.Token });
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            var member = await accepted.Content.ReadFromJsonAsync<HouseholdSummary>();
            Assert.NotNull(member);
            Assert.Equal(household.Id, member.Id);
            Assert.Equal("Member", member.Role);
        }
        finally
        {
            await using (var scope = api.Services.CreateAsyncScope())
            {
                var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
                var users = database.Users.Where(item => item.Email == email).Select(item => item.Id);
                await database.PendingRegistrations.Where(item => users.Contains(item.UserId))
                    .ExecuteDeleteAsync();
            }
            await DeleteTestHouseholdsAsync(api, ownerEmail);
            await DeleteTestUserAsync(api, email);
            await DeleteTestUserAsync(api, ownerEmail);
        }
    }

    [Fact]
    public async Task Reinstatement_RequiresFreshTargetedConsentAndRestoresOnlyMember()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var ownerClient = factory.CreateClient();
        using var recipientClient = factory.CreateClient();
        using var adminClient = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var recipientEmail = await CreateTestUserAsync(factory);
        var adminEmail = await CreateTestUserAsync(factory);

        try
        {
            var ownerCsrf = await LoginForInvitationAsync(ownerClient, ownerEmail);
            var recipientCsrf = await LoginForInvitationAsync(recipientClient, recipientEmail);
            var adminCsrf = await LoginForInvitationAsync(adminClient, adminEmail);
            var household = await CreateInvitationTestHouseholdAsync(ownerClient, ownerCsrf,
                "Reinstatement Test");
            var path = $"/api/households/{household.Id}";
            var invitations = $"{path}/invitations";
            var original = await CreateInvitationAsync(ownerClient, ownerCsrf, invitations,
                new { Email = recipientEmail });
            var ordinary = await CreateInvitationAsync(ownerClient, ownerCsrf, invitations,
                new { Email = recipientEmail });

            await using var scope = factory.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<RootedHearthsDbContext>();
            var recipient = await database.Users.SingleAsync(item => item.Email == recipientEmail);
            var admin = await database.Users.SingleAsync(item => item.Email == adminEmail);
            var recipientId = recipient.Id;
            var reinstatePath = $"{invitations}/reinstate/{recipientId}";
            Assert.Equal(InvitationAcceptanceStatus.Accepted,
                (await AcceptTestInvitationAsync(factory, recipientId, original.Token)).Status);

            database.HouseholdMemberships.Add(new HouseholdMembership
            {
                HouseholdId = household.Id, UserId = admin.Id,
                Status = MembershipStatus.Active, Role = HouseholdRole.Administrator
            });
            await database.SaveChangesAsync();
            var initial = await database.HouseholdMemberships.AsNoTracking().SingleAsync(item =>
                item.HouseholdId == household.Id && item.UserId == recipientId);

            using var promotion = await SendApiRequestAsync(ownerClient, HttpMethod.Patch,
                $"{path}/members/{recipientId}/role", ownerCsrf,
                new { ExpectedRole = "Member", Role = "Administrator" });
            Assert.Equal(HttpStatusCode.NoContent, promotion.StatusCode);
            using var removal = await SendApiRequestAsync(ownerClient, HttpMethod.Post,
                $"{path}/members/{recipientId}/remove", ownerCsrf, new { ExpectedRole = "Administrator" });
            Assert.Equal(HttpStatusCode.NoContent, removal.StatusCode);

            using var deniedDirectory = await recipientClient.GetAsync($"{invitations}/former-members");
            Assert.Equal(HttpStatusCode.NotFound, deniedDirectory.StatusCode);
            var former = await ownerClient.GetFromJsonAsync<FormerHouseholdMemberSummary[]>(
                $"{invitations}/former-members");
            Assert.NotNull(former);
            Assert.Equal(recipientId, Assert.Single(former!).UserId);
            var adminFormer = await adminClient.GetFromJsonAsync<FormerHouseholdMemberSummary[]>(
                $"{invitations}/former-members");
            Assert.NotNull(adminFormer);
            Assert.Empty(adminFormer!);
            using var forbidden = await SendApiRequestAsync(adminClient, HttpMethod.Post,
                reinstatePath, adminCsrf, new { Email = recipientEmail });
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            using var missingCsrf = await SendApiRequestAsync(ownerClient, HttpMethod.Post,
                reinstatePath, body: new { Email = recipientEmail });
            Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
            using var mismatchedContact = await SendApiRequestAsync(ownerClient, HttpMethod.Post,
                reinstatePath, ownerCsrf, new { Email = adminEmail });
            Assert.Equal(HttpStatusCode.BadRequest, mismatchedContact.StatusCode);

            Assert.Equal(InvitationAcceptanceStatus.MembershipExists,
                (await AcceptTestInvitationAsync(factory, recipientId, ordinary.Token)).Status);
            var first = await CreateInvitationAsync(ownerClient, ownerCsrf, reinstatePath,
                new { Email = recipientEmail });
            var second = await CreateInvitationAsync(ownerClient, ownerCsrf, reinstatePath,
                new { Email = recipientEmail });
            using var stillDenied = await recipientClient.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, stillDenied.StatusCode);
            Assert.Equal(InvitationAcceptanceStatus.Unavailable,
                (await AcceptTestInvitationAsync(factory, admin.Id, first.Token)).Status);

            // Distinct invitations for the same removal race; only one can restore access.
            var attempts = await Task.WhenAll(
                AcceptTestInvitationAsync(factory, recipientId, first.Token),
                AcceptTestInvitationAsync(factory, recipientId, second.Token));
            Assert.Single(attempts, item => item.Status == InvitationAcceptanceStatus.Accepted);
            Assert.Single(attempts, item => item.Status == InvitationAcceptanceStatus.Unavailable);
            var reinstated = await database.HouseholdMemberships.AsNoTracking().SingleAsync(item =>
                item.HouseholdId == household.Id && item.UserId == recipientId);
            Assert.Equal(initial.JoinedAtUtc, reinstated.JoinedAtUtc);
            Assert.Equal(MembershipStatus.Active, reinstated.Status);
            Assert.Equal(HouseholdRole.Member, reinstated.Role);
            var audit = Assert.Single(await database.HouseholdMemberRemovalEvents.AsNoTracking()
                .Where(item => item.HouseholdId == household.Id).ToListAsync());
            var auditInvites = await database.HouseholdInvitations.AsNoTracking()
                .Where(item => item.ReinstatementRemovalEventId == audit.Id).ToListAsync();
            var accepted = Assert.Single(auditInvites, item => item.AcceptedAtUtc != null);
            Assert.Equal<Guid?>(recipientId, accepted.AcceptedByUserId);
            Assert.Single(auditInvites, item => item.RevokedAtUtc != null);
            using var accessible = await recipientClient.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, accessible.StatusCode);

            // Leave again; both older reinstatement tokens and ordinary
            // invitations must be unable to restore the new revocation.
            using var departure = await SendApiRequestAsync(recipientClient, HttpMethod.Post,
                $"{path}/leave", recipientCsrf, new { ExpectedRole = "Member" });
            Assert.Equal(HttpStatusCode.NoContent, departure.StatusCode);
            Assert.Equal(InvitationAcceptanceStatus.Unavailable,
                (await AcceptTestInvitationAsync(factory, recipientId, first.Token)).Status);
            Assert.Equal(InvitationAcceptanceStatus.Unavailable,
                (await AcceptTestInvitationAsync(factory, recipientId, second.Token)).Status);
            Assert.Equal(InvitationAcceptanceStatus.MembershipExists,
                (await AcceptTestInvitationAsync(factory, recipientId, ordinary.Token)).Status);
            var fresh = await CreateInvitationAsync(adminClient, adminCsrf, reinstatePath,
                new { Email = recipientEmail });
            Assert.Equal(InvitationAcceptanceStatus.Accepted,
                (await AcceptTestInvitationAsync(factory, recipientId, fresh.Token)).Status);
            Assert.Equal(2, await database.HouseholdInvitations.CountAsync(item =>
                item.HouseholdId == household.Id && item.ReinstatementRemovalEventId != null
                && item.AcceptedAtUtc != null));
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, recipientEmail);
            await DeleteTestUserAsync(factory, adminEmail);
        }
    }

    [Fact]
    public async Task InvitationAcceptanceApi_UsesAuthenticatedRecipientAndRequiresCsrf()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var ownerClient = factory.CreateClient();
        using var recipientClient = factory.CreateClient();
        using var otherClient = factory.CreateClient();
        var ownerEmail = await CreateTestUserAsync(factory);
        var email = await CreateTestUserAsync(factory);
        var otherEmail = await CreateTestUserAsync(factory);

        try
        {
            var ownerCsrf = await LoginForInvitationAsync(ownerClient, ownerEmail);
            var household = await CreateInvitationTestHouseholdAsync(
                ownerClient, ownerCsrf, "Acceptance API Test");
            var invite = await CreateInvitationAsync(ownerClient, ownerCsrf,
                $"/api/households/{household.Id}/invitations", new { Email = email });
            var path = "/api/household-invitations/accept";
            var userId = await SetTestContactsAsync(factory, email, true, "+12025550173");

            using var anonymous = await SendApiRequestAsync(otherClient, HttpMethod.Post,
                path, await GetCsrfTokenAsync(otherClient), new { Token = invite.Token });
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            Assert.True(anonymous.Headers.CacheControl?.NoStore == true);

            var otherCsrf = await LoginForInvitationAsync(otherClient, otherEmail);
            using var wrongUser = await SendApiRequestAsync(otherClient, HttpMethod.Post,
                path, otherCsrf, new { Token = invite.Token, UserId = userId });
            Assert.Equal(HttpStatusCode.NotFound, wrongUser.StatusCode);

            var csrf = await LoginForInvitationAsync(recipientClient, email);
            using var missingCsrf = await SendApiRequestAsync(recipientClient, HttpMethod.Post,
                path, body: new { Token = invite.Token });
            Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
            using var accepted = await SendApiRequestAsync(recipientClient, HttpMethod.Post,
                path, csrf, new { Token = invite.Token });
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            Assert.True(accepted.Headers.CacheControl?.NoStore == true);

            using var replay = await SendApiRequestAsync(recipientClient, HttpMethod.Post,
                path, csrf, new { Token = invite.Token });
            Assert.Equal(HttpStatusCode.NotFound, replay.StatusCode);
        }
        finally
        {
            await DeleteTestHouseholdsAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, ownerEmail);
            await DeleteTestUserAsync(factory, email);
            await DeleteTestUserAsync(factory, otherEmail);
        }
    }

    [Fact]
    public async Task RegistrationApi_BoundsRequestsAndThrottlesEnrollmentTraffic()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = CreateFactory(baseFactory);
        using var api = CreateEnrollmentApiFactory(factory, true, new VerificationDelivery());
        using var client = api.CreateClient();

        using var oversized = await SendApiRequestAsync(client, HttpMethod.Post,
            "/api/registration/start", body: new { DisplayName = new string('x', 9000) });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
        Assert.True(oversized.Headers.CacheControl?.NoStore == true);

        for (var i = 0; i < 20; i++)
        {
            using var response = await client.GetAsync("/api/registration/session");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var limited = await client.GetAsync("/api/registration/session");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.CacheControl?.NoStore == true);
    }

}
