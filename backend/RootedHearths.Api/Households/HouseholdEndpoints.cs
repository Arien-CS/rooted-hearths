using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;

namespace RootedHearths.Api.Households;

public static class HouseholdEndpoints
{
    public static void MapRootedHearthsHouseholds(
        this WebApplication app)
    {
        var households = app.MapGroup("/api/households")
            .RequireAuthorization();

        // Retrieve accessible households.
        households.MapGet("", async (
            HttpContext context,
            HouseholdService service,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";

            if (!TryGetUserId(context, out var userId))
            {
                return Results.Unauthorized();
            }

            var results = await service.ListAsync(
                userId, cancellationToken);

            return Results.Ok(results);
        });

        // Retrieve a specific household.
        households.MapGet("/{id:guid}", async (
            Guid id,
            HttpContext context,
            HouseholdService service,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";

            if (!TryGetUserId(context, out var userId))
            {
                return Results.Unauthorized();
            }

            var household = await service.GetAsync(
                userId, id, cancellationToken);

            return household is null
                ? Results.NotFound()
                : Results.Ok(household);
        });

        // Create a household.
        households.MapPost("", async (
            CreateHouseholdRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            HouseholdService service,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";

            if (!TryGetUserId(context, out var userId))
            {
                return Results.Unauthorized();
            }

            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest(
                    "Invalid security token.");
            }

            if (string.IsNullOrWhiteSpace(request.Name)
                || request.Name.Trim().Length > 120)
            {
                return Results.BadRequest(
                    "Household name must contain 1 to 120 characters.");
            }

            var household = await service.CreateAsync(
                userId,
                request.Name,
                cancellationToken);

            if (household is null)
            {
                return Results.Conflict(new
                {
                    Message = "You already belong to a household with this name."
                });
            }

            return Results.Created(
                $"/api/households/{household.Id}",
                household);
        });
        // Rename a household.
    households.MapPatch("/{id:guid}", async (
        Guid id,
        RenameHouseholdRequest request,
        HttpContext context,
        IAntiforgery antiforgery,
        HouseholdService service,
        CancellationToken cancellationToken) =>
    {
        context.Response.Headers.CacheControl = "no-store";

        if (!TryGetUserId(context, out var userId))
        {
            return Results.Unauthorized();
        }

        try
        {
            await antiforgery.ValidateRequestAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.BadRequest(
                "Invalid security token.");
        }

        if (id == Guid.Empty
            || string.IsNullOrWhiteSpace(request.Name)
            || request.Name.Trim().Length > 120)
        {
            return Results.BadRequest(
                "Invalid household information.");
        }

        var result = await service.RenameAsync(
            userId,
            id,
            request.Name,
            cancellationToken);

        return result.Status switch
        {
            HouseholdRenameStatus.Success =>
                Results.Ok(result.Household),

            HouseholdRenameStatus.NotFound =>
                Results.NotFound(),

            HouseholdRenameStatus.Forbidden =>
                Results.StatusCode(StatusCodes.Status403Forbidden),

            HouseholdRenameStatus.DuplicateName =>
                Results.Conflict(new
                {
                    Message = "You already belong to a household with this name."
                }),

            _ => Results.StatusCode(
                StatusCodes.Status500InternalServerError)
        };
    });
    }

    private static bool TryGetUserId(
        HttpContext context,
        out Guid userId)
    {
        return Guid.TryParse(
            context.User.FindFirstValue(
                ClaimTypes.NameIdentifier),
            out userId)
            && userId != Guid.Empty;
    }

    public record CreateHouseholdRequest(string? Name);

public record RenameHouseholdRequest(string? Name);
}