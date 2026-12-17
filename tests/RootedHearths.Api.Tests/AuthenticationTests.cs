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
}