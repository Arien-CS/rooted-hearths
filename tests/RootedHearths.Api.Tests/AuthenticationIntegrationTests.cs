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
}