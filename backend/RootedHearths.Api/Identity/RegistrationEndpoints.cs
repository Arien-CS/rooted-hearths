using Microsoft.AspNetCore.Antiforgery;

namespace RootedHearths.Api.Identity;

public static class RegistrationEndpoints
{
    public const string RateLimitPolicy = "registration";
    public const string Prefix = "/api/registration";
    public const string DevelopmentCookieName = "RootedHearths.Enrollment";
    public const string ProductionCookieName = "__Host-RootedHearths.Enrollment";

    public static void MapRootedHearthsRegistration(this WebApplication app)
    {
        var usesDevelopmentDelivery = app.Services.GetRequiredService<IServiceProviderIsService>()
            .IsService(typeof(DevelopmentMailpitDelivery));

        var registration = app.MapGroup(Prefix)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicy);

        registration.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            context.Response.Headers.CacheControl = "no-store";

            // Enrollment is disabled by default. Never create pending accounts
            // if there is no independently configured delivery implementation.
            if (!app.Configuration.GetValue<bool>("Registration:Enabled")
                || !context.RequestServices.GetRequiredService<IServiceProviderIsService>()
                    .IsService(typeof(IContactVerificationDelivery)))
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            if (usesDevelopmentDelivery
                && (!app.Environment.IsDevelopment()
                    || !app.Configuration.GetValue<bool>(DevelopmentMailpitDelivery.ConfigurationKey)
                    || !DevelopmentMailpitDelivery.IsLoopback(context.Connection.RemoteIpAddress)))
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            if (context.User.Identity?.IsAuthenticated == true)
            {
                return Results.Conflict("Sign out before creating an account.");
            }

            if (HttpMethods.IsPost(context.Request.Method))
            {
                try
                {
                    await context.RequestServices.GetRequiredService<IAntiforgery>()
                        .ValidateRequestAsync(context);
                }
                catch (AntiforgeryValidationException)
                {
                    return Results.BadRequest("Invalid security token.");
                }
            }

            return await next(invocation);
        });

        registration.MapPost("/start", async (
            StartRegistrationRequest request, HttpContext context,
            InvitationRegistrationService service, CancellationToken cancellationToken) =>
        {
            if (TryReadCookie(context, app.Environment, out var existingId, out var existingSecret)
                && await service.ValidateAsync(existingId, existingSecret, cancellationToken) is not null)
            {
                return Results.Conflict("A registration is already in progress.");
            }

            if (usesDevelopmentDelivery
                && !DevelopmentMailpitDelivery.IsTestRegistration(request.Email, request.PhoneNumber))
            {
                return Results.BadRequest("Development registration requires fictional contacts.");
            }

            var result = await service.BeginAsync(request.InvitationToken, request.DisplayName,
                request.Email, request.PhoneNumber, cancellationToken);

            if (result.Status != RegistrationStartStatus.Started || result.Capability is null)
            {
                // Do not distinguish an existing email, an invalid token, or a
                // recipient mismatch to an anonymous caller.
                return Results.BadRequest("Unable to begin registration.");
            }

            var capability = result.Capability;
            var options = EnrollmentCookieOptions(context, app.Environment);
            options.Expires = capability.ExpiresAtUtc;
            context.Response.Cookies.Append(CookieName(app.Environment),
                $"{capability.RegistrationId:N}.{capability.Secret}", options);

            return Results.Json(new RegistrationStatusResponse(false, false, capability.ExpiresAtUtc),
                statusCode: StatusCodes.Status201Created);
        });

        registration.MapGet("/session", async (
            HttpContext context, InvitationRegistrationService service, CancellationToken cancellationToken) =>
        {
            if (!TryReadCookie(context, app.Environment, out var id, out var secret))
            {
                return Results.Unauthorized();
            }

            var snapshot = await service.ValidateAsync(id, secret, cancellationToken);
            if (snapshot is null)
            {
                ClearCookie(context, app.Environment);
                return Results.Unauthorized();
            }

            return Results.Ok(new RegistrationStatusResponse(
                snapshot.EmailConfirmed, snapshot.PhoneConfirmed, snapshot.ExpiresAtUtc));
        });

        registration.MapPost("/verification/issue", async (
            IssueRegistrationChallengeRequest request, HttpContext context,
            CancellationToken cancellationToken) =>
        {
            if (!TryReadCookie(context, app.Environment, out var id, out var secret))
            {
                return Results.Unauthorized();
            }

            var channel = request.Channel switch
            {
                "Email" => ContactVerificationChannel.Email,
                "Phone" => ContactVerificationChannel.Phone,
                _ => (ContactVerificationChannel?)null
            };

            if (channel is null)
            {
                return Results.BadRequest("Invalid verification channel.");
            }

            // Resolve only after the enablement and delivery checks in the filter.
            var service = context.RequestServices.GetRequiredService<ContactVerificationService>();
            var result = await service.IssueForRegistrationAsync(id, secret, channel.Value, cancellationToken);
            return result.Status switch
            {
                ContactChallengeIssueStatus.Issued => Results.Ok(
                    new ChallengeResponse(result.ChallengeId, result.ExpiresAtUtc)),
                ContactChallengeIssueStatus.NotFound => Results.Unauthorized(),
                ContactChallengeIssueStatus.Cooldown or ContactChallengeIssueStatus.RateLimited =>
                    Results.StatusCode(StatusCodes.Status429TooManyRequests),
                ContactChallengeIssueStatus.AlreadyVerified => Results.Conflict("Contact already verified."),
                ContactChallengeIssueStatus.DeliveryFailed =>
                    Results.StatusCode(StatusCodes.Status503ServiceUnavailable),
                _ => Results.BadRequest("Unable to issue verification.")
            };
        });

        registration.MapPost("/verification/confirm", async (
            ConfirmRegistrationChallengeRequest request, HttpContext context,
            CancellationToken cancellationToken) =>
        {
            if (!TryReadCookie(context, app.Environment, out var id, out var secret))
            {
                return Results.Unauthorized();
            }

            var service = context.RequestServices.GetRequiredService<ContactVerificationService>();
            var status = await service.ConfirmForRegistrationAsync(
                id, secret, request.ChallengeId, request.Code, cancellationToken);
            return status switch
            {
                ContactChallengeConfirmStatus.Confirmed => Results.NoContent(),
                ContactChallengeConfirmStatus.NotFound => Results.Unauthorized(),
                ContactChallengeConfirmStatus.AttemptsExhausted or ContactChallengeConfirmStatus.RateLimited =>
                    Results.StatusCode(StatusCodes.Status429TooManyRequests),
                _ => Results.BadRequest("Unable to confirm verification.")
            };
        });

        registration.MapPost("/activate", async (
            ActivateRegistrationRequest request, HttpContext context,
            InvitationRegistrationService service, CancellationToken cancellationToken) =>
        {
            if (!TryReadCookie(context, app.Environment, out var id, out var secret))
            {
                return Results.Unauthorized();
            }

            var status = await service.ActivateAsync(id, secret, request.Password, cancellationToken);
            if (status == RegistrationActivationStatus.Activated)
            {
                ClearCookie(context, app.Environment);
                return Results.NoContent();
            }

            return status switch
            {
                RegistrationActivationStatus.Unavailable => Results.Unauthorized(),
                RegistrationActivationStatus.VerificationRequired => Results.Conflict("Verify both contacts first."),
                RegistrationActivationStatus.InvalidPassword => Results.BadRequest("Password does not meet requirements."),
                _ => Results.BadRequest("Unable to activate account.")
            };
        });
    }

    private static string CookieName(IWebHostEnvironment environment) =>
        environment.IsDevelopment() ? DevelopmentCookieName : ProductionCookieName;

    private static CookieOptions EnrollmentCookieOptions(HttpContext context,
        IWebHostEnvironment environment) => new()
    {
        HttpOnly = true,
        Secure = !environment.IsDevelopment() || context.Request.IsHttps,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        IsEssential = true
    };

    private static void ClearCookie(HttpContext context, IWebHostEnvironment environment) =>
        context.Response.Cookies.Delete(CookieName(environment),
            EnrollmentCookieOptions(context, environment));

    private static bool TryReadCookie(HttpContext context, IWebHostEnvironment environment,
        out Guid id, out string? secret)
    {
        id = Guid.Empty;
        secret = null;
        if (!context.Request.Cookies.TryGetValue(CookieName(environment), out var value)
            || value is not { Length: 76 } || value[32] != '.'
            || !Guid.TryParseExact(value[..32], "N", out id) || id == Guid.Empty)
        {
            return false;
        }

        secret = value[33..];
        return secret.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
    }

    public sealed record StartRegistrationRequest(
        string? InvitationToken, string? DisplayName, string? Email, string? PhoneNumber)
    {
        public override string ToString() => nameof(StartRegistrationRequest) + " (redacted)";
    }

    public sealed record IssueRegistrationChallengeRequest(string? Channel);
    public sealed record ConfirmRegistrationChallengeRequest(Guid ChallengeId, string? Code)
    {
        public override string ToString() => nameof(ConfirmRegistrationChallengeRequest) + " (redacted)";
    }

    public sealed record ActivateRegistrationRequest(string? Password)
    {
        public override string ToString() => nameof(ActivateRegistrationRequest) + " (redacted)";
    }

    public sealed record RegistrationStatusResponse(
        bool EmailConfirmed, bool PhoneConfirmed, DateTimeOffset ExpiresAtUtc);
    public sealed record ChallengeResponse(Guid? ChallengeId, DateTimeOffset? ExpiresAtUtc);
}
