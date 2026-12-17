using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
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

        await database.HouseholdMemberships
            .Where(membership =>
                householdIds.Contains(membership.HouseholdId))
            .ExecuteDeleteAsync();

        await database.Households
            .Where(household => householdIds.Contains(household.Id))
            .ExecuteDeleteAsync();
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
}