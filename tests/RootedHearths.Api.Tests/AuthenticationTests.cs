using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace RootedHearths.Api.Tests;

public class AuthenticationTests
    : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;

    public AuthenticationTests(
        WebApplicationFactory<Program> factory)
    {
        _client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });
    }

    [Fact]
    public async Task SessionEndpoint_RejectsUnauthenticatedUsers()
    {
        var response = await _client.GetAsync(
            "/api/auth/session");

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            response.StatusCode);

        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task CsrfEndpoint_IssuesSecurityToken()
    {
        var response = await _client.GetAsync(
            "/api/auth/csrf");

        Assert.Equal(
            HttpStatusCode.NoContent,
            response.StatusCode);

        Assert.True(
            response.Headers.TryGetValues(
                "Set-Cookie", out var cookies));

        Assert.Contains(cookies!, cookie =>
            cookie.StartsWith("XSRF-TOKEN="));
    }

    [Fact]
    public async Task LoginWithoutCsrfToken_IsRejected()
    {
        var response = await _client.PostAsJsonAsync(
            "/api/auth/login",
            new
            {
                Email = "example@example.com",
                Password = "FictionalTestPassword"
            });

        Assert.Equal(
            HttpStatusCode.BadRequest,
            response.StatusCode);
    }

    [Fact]
    public async Task UnauthenticatedLogout_IsRejected()
    {
        var response = await _client.PostAsync(
            "/api/auth/logout", null);

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            response.StatusCode);
    }
    [Fact]
    public async Task HouseholdEndpoints_RejectUnauthenticatedUsers()
    {
        var list = await _client.GetAsync("/api/households");

        var detail = await _client.GetAsync(
            $"/api/households/{Guid.NewGuid()}");

        var create = await _client.PostAsJsonAsync(
            "/api/households",
            new { Name = "Test Household" });

        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, detail.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);

        using var delete = await _client.PostAsJsonAsync(
            $"/api/households/{Guid.NewGuid()}/delete",
            new { ConfirmationName = "Test Household" });

        Assert.Equal(HttpStatusCode.Unauthorized, delete.StatusCode);

        using var deleted = await _client.GetAsync("/api/households/deleted");
        using var restore = await _client.PostAsync(
            $"/api/households/{Guid.NewGuid()}/restore", null);

        Assert.Equal(HttpStatusCode.Unauthorized, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, restore.StatusCode);
    }

    [Fact]
    public async Task InvitationEndpoints_RejectUnauthenticatedUsers()
    {
        var url = $"/api/households/{Guid.NewGuid()}/invitations";

        using var list = await _client.GetAsync(url);
        using var create = await _client.PostAsJsonAsync(
            url, new { Email = "recipient@example.test" });
        using var revoke = await _client.PostAsync(
            $"{url}/{Guid.NewGuid()}/revoke", null);

        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, revoke.StatusCode);
    }
}
