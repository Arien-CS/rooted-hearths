using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using RootedHearths.Api.Data;
using RootedHearths.Api.Identity;
using RootedHearths.Api.Households;

var isSetupCommand = args is ["setup-user"];

var builder = WebApplication.CreateBuilder(
    isSetupCommand ? Array.Empty<string>() : args);


builder.Services.AddDbContext<RootedHearthsDbContext>(
    options =>
    {
        var connectionString =
            builder.Configuration.GetConnectionString(
                "RootedHearths");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Database connection is not configured.");
        }

        options.UseNpgsql(connectionString);
    });

builder.Services.AddRootedHearthsIdentity(
    builder.Environment.IsDevelopment());

builder.Services.AddScoped<HouseholdService>();
builder.Services.AddScoped<HouseholdInvitationService>();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (context, _) =>
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return ValueTask.CompletedTask;
    };

    options.AddPolicy(
        HouseholdInvitationEndpoints.RateLimitPolicy,
        context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

var app = builder.Build();
if (isSetupCommand)
{
    if (!app.Environment.IsDevelopment())
    {
        Console.Error.WriteLine(
            "Initial user setup is restricted to development.");

        Environment.ExitCode = 1;
        return;
    }

    Environment.ExitCode =
        await InitialUserSetup.RunAsync(app.Services);

    return;
}

app.UseRouting();

app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/api/health", () => Results.Ok(new
{
    Status = "healthy",
    Application = "Rooted Hearths"
}))
.AllowAnonymous();

app.MapGet("/api/auth/session", (HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";

    return Results.Ok(new
    {
        UserId = context.User.FindFirstValue(
            ClaimTypes.NameIdentifier)
    });
});

app.MapRootedHearthsAuth();
app.MapRootedHearthsHouseholds();
app.MapRootedHearthsHouseholdInvitations();
app.Run();

public partial class Program { }