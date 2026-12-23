using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RootedHearths.Api.Calendar;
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
builder.Services.AddScoped<CalendarService>();
builder.Services.AddScoped<HouseholdInvitationService>();
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddScoped<InvitationRegistrationService>();

DevelopmentMailpitDelivery.Register(
    builder.Services,
    builder.Environment.IsDevelopment(),
    builder.Configuration.GetValue<bool>(DevelopmentMailpitDelivery.ConfigurationKey));

// Resolve the optional delivery port only from an enabled enrollment route.
// A factory avoids validating an unconfigured delivery service at application startup.
builder.Services.AddScoped<ContactVerificationService>(services => new ContactVerificationService(
    services.GetRequiredService<RootedHearthsDbContext>(),
    services.GetRequiredService<UserManager<ApplicationUser>>(),
    services.GetRequiredService<ILookupNormalizer>(),
    services.GetRequiredService<IContactVerificationDelivery>(),
    services.GetRequiredService<TimeProvider>()));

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

    options.AddPolicy(
        CalendarEndpoints.RateLimitPolicy,
        context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy(
        RegistrationEndpoints.RateLimitPolicy,
        context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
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

// Include early authorization, invalid-body and throttling responses in
// the no-store policy; bound enrollment, acceptance and calendar request bodies.
app.Use(async (context, next) =>
{
    var isCalendar = context.GetEndpoint()?.Metadata.GetMetadata<CalendarEndpointMarker>() is not null;
    if (isCalendar || context.Request.Path.StartsWithSegments(RegistrationEndpoints.Prefix)
        || context.Request.Path.StartsWithSegments("/api/household-invitations/accept"))
    {
        context.Response.Headers.CacheControl = "no-store";
        long maximumBodyBytes = isCalendar ? 32768 : 8192;
        if (context.Request.ContentLength > maximumBodyBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        var limit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is { IsReadOnly: false }
            && (limit.MaxRequestBodySize is null || limit.MaxRequestBodySize > maximumBodyBytes))
        {
            limit.MaxRequestBodySize = maximumBodyBytes;
        }
    }

    await next(context);
});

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
app.MapRootedHearthsCalendar();
app.MapRootedHearthsHouseholdInvitations();
app.MapRootedHearthsRegistration();
app.Run();

public partial class Program { }