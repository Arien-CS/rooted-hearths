using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace RootedHearths.Api.Tests;

public class HealthEndpointTests
    : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;

    public HealthEndpointTests(
        WebApplicationFactory<Program> factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task HealthEndpoint_ReturnsOk()
    {
        var response = await _client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task HealthEndpoint_ReturnsCorrectData()
    {
        var response = await _client
            .GetFromJsonAsync<HealthResponse>("/api/health");

        Assert.NotNull(response);
        Assert.Equal("healthy", response.Status);
        Assert.Equal("Rooted Hearths", response.Application);
    }

    private record HealthResponse(
        string Status,
        string Application);
}