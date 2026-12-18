using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace RootedHearths.Api.Identity;

public static class AuthEndpoints
{
    public static void MapRootedHearthsAuth(
        this WebApplication app)
    {
        var auth = app.MapGroup("/api/auth");

        auth.MapGet("/csrf", (
            HttpContext context,
            IAntiforgery antiforgery) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var tokens = antiforgery.GetAndStoreTokens(context);

            context.Response.Cookies.Append(
                "XSRF-TOKEN",
                tokens.RequestToken!,
                new CookieOptions
                {
                    HttpOnly = false,
                    Secure = !app.Environment.IsDevelopment()
                        || context.Request.IsHttps,
                    SameSite = SameSiteMode.Strict,
                    Path = "/"
                });

            return Results.NoContent();
        })
        .AllowAnonymous();

        auth.MapPost("/login", async (
            LoginRequest request,
            HttpContext context,
            IAntiforgery antiforgery) =>
        {
            context.Response.Headers.CacheControl = "no-store";

            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest(
                    "Invalid security token.");
            }

            if (context.User.Identity?.IsAuthenticated == true)
            {
                return Results.Conflict();
            }

            if (string.IsNullOrWhiteSpace(request.Email)
                || request.Email.Length > 256
                || string.IsNullOrEmpty(request.Password)
                || request.Password.Length > 128)
            {
                return Results.BadRequest();
            }

            var signInManager = context.RequestServices
                .GetRequiredService<SignInManager<ApplicationUser>>();

            var result = await signInManager.PasswordSignInAsync(
                request.Email.Trim(),
                request.Password,
                isPersistent: false,
                lockoutOnFailure: true);

            if (!result.Succeeded)
            {
                return Results.Unauthorized();
            }

            context.Response.Cookies.Delete("XSRF-TOKEN");

            return Results.NoContent();
        })
        .AllowAnonymous()
        .RequireRateLimiting("auth-login");

        auth.MapPost("/logout", async (
            HttpContext context,
            IAntiforgery antiforgery) =>
        {
            context.Response.Headers.CacheControl = "no-store";

            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest(
                    "Invalid security token.");
            }

            var signInManager = context.RequestServices
                .GetRequiredService<SignInManager<ApplicationUser>>();

            await signInManager.SignOutAsync();

            context.Response.Cookies.Delete("XSRF-TOKEN");

            return Results.NoContent();
        })
        .RequireAuthorization();
    }

    public record LoginRequest(
        string? Email,
        string? Password);
}