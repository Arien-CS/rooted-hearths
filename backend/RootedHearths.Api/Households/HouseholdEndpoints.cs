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

        // List active members without exposing their private contact information.
        households.MapGet("/{id:guid}/members", async (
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

            var members = await service.ListMembersAsync(userId, id, cancellationToken);
            return members is null ? Results.NotFound() : Results.Ok(members);
        });

        // Promote/demote a non-owner member. Ownership is deliberately excluded.
        households.MapPatch("/{id:guid}/members/{targetId:guid}/role", async (
            Guid id,
            Guid targetId,
            ChangeMemberRoleRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            HouseholdService service,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!TryGetUserId(context, out var userId))
                return Results.Unauthorized();

            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest("Invalid security token.");
            }

            var expected = ParseManageableRole(request.ExpectedRole);
            var role = ParseManageableRole(request.Role);
            if (expected is null || role is null || expected == role)
                return Results.BadRequest("Invalid role change.");

            var result = await service.ChangeMemberRoleAsync(
                userId, id, targetId, expected.Value, role.Value, cancellationToken);
            return result switch
            {
                HouseholdRoleChangeStatus.Success => Results.NoContent(),
                HouseholdRoleChangeStatus.NotFound => Results.NotFound(),
                HouseholdRoleChangeStatus.Forbidden => Results.StatusCode(StatusCodes.Status403Forbidden),
                HouseholdRoleChangeStatus.InvalidInput => Results.BadRequest("Invalid role change."),
                HouseholdRoleChangeStatus.Conflict => Results.Conflict("Membership role changed. Refresh and try again."),
                _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
            };
        });

        // Revoke another user's membership without deleting their account.
        households.MapPost("/{id:guid}/members/{targetId:guid}/remove", async (
            Guid id,
            Guid targetId,
            RemoveMemberRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            HouseholdService service,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!TryGetUserId(context, out var userId))
                return Results.Unauthorized();

            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest("Invalid security token.");
            }

            var expected = ParseManageableRole(request.ExpectedRole);
            if (expected is null)
                return Results.BadRequest("Invalid membership role.");

            var result = await service.RemoveMemberAsync(
                userId, id, targetId, expected.Value, cancellationToken);
            return result switch
            {
                HouseholdMemberRemovalStatus.Success => Results.NoContent(),
                HouseholdMemberRemovalStatus.NotFound => Results.NotFound(),
                HouseholdMemberRemovalStatus.Forbidden => Results.StatusCode(StatusCodes.Status403Forbidden),
                HouseholdMemberRemovalStatus.InvalidInput => Results.BadRequest("Invalid membership removal."),
                HouseholdMemberRemovalStatus.Conflict => Results.Conflict("Membership role changed. Refresh and try again."),
                _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
            };
        });

        // Voluntary departure always acts on the authenticated caller.
        households.MapPost("/{id:guid}/leave", async (
            Guid id,
            LeaveHouseholdRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            HouseholdService service,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!TryGetUserId(context, out var userId))
                return Results.Unauthorized();

            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest("Invalid security token.");
            }

            var expected = request.ExpectedRole == "Owner"
                ? HouseholdRole.Owner : ParseManageableRole(request.ExpectedRole);
            if (expected is null)
                return Results.BadRequest("Invalid membership role.");

            var result = await service.LeaveAsync(userId, id, expected.Value, cancellationToken);
            return result switch
            {
                HouseholdDepartureStatus.Success => Results.NoContent(),
                HouseholdDepartureStatus.NotFound => Results.NotFound(),
                HouseholdDepartureStatus.InvalidInput => Results.BadRequest("Invalid household departure."),
                HouseholdDepartureStatus.Conflict => Results.Conflict("Membership role changed. Refresh and try again."),
                HouseholdDepartureStatus.LastOwner => Results.Json(
                    new { Message = "The last active owner cannot leave the household." },
                    statusCode: StatusCodes.Status403Forbidden),
                _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
            };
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

        // Soft-delete a household after exact-name confirmation.
        households.MapPost("/{id:guid}/delete", async (
            Guid id,
            DeleteHouseholdRequest request,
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
                return Results.BadRequest("Invalid security token.");
            }

            if (id == Guid.Empty
                || string.IsNullOrWhiteSpace(request.ConfirmationName)
                || request.ConfirmationName.Length > 120)
            {
                return Results.BadRequest("Invalid confirmation name.");
            }

            var status = await service.DeleteAsync(
                userId,
                id,
                request.ConfirmationName,
                cancellationToken);

            return status switch
            {
                HouseholdDeleteStatus.Success =>
                    Results.NoContent(),

                HouseholdDeleteStatus.NotFound =>
                    Results.NotFound(),

                HouseholdDeleteStatus.Forbidden =>
                    Results.StatusCode(StatusCodes.Status403Forbidden),

                HouseholdDeleteStatus.ConfirmationMismatch =>
                    Results.BadRequest(new
                    {
                        Message = "The household name does not match."
                    }),

                _ => Results.StatusCode(
                    StatusCodes.Status500InternalServerError)
            };
        });

        // List recoverable deleted households for active owners.
        households.MapGet("/deleted", async (
            HttpContext context,
            HouseholdService service,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";

            if (!TryGetUserId(context, out var userId))
            {
                return Results.Unauthorized();
            }

            return Results.Ok(await service.ListDeletedAsync(
                userId, cancellationToken));
        });

        // Restore a deleted household during its recovery window.
        households.MapPost("/{id:guid}/restore", async (
            Guid id,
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
                return Results.BadRequest("Invalid security token.");
            }

            if (id == Guid.Empty)
            {
                return Results.BadRequest("Invalid household identifier.");
            }

            var result = await service.RestoreAsync(
                userId, id, cancellationToken);

            return result.Status switch
            {
                HouseholdRestoreStatus.Success => Results.Ok(result.Household),
                HouseholdRestoreStatus.NotFound => Results.NotFound(),
                HouseholdRestoreStatus.Forbidden =>
                    Results.StatusCode(StatusCodes.Status403Forbidden),
                HouseholdRestoreStatus.Expired =>
                    Results.StatusCode(StatusCodes.Status410Gone),
                HouseholdRestoreStatus.DuplicateName =>
                    Results.Conflict(new
                    {
                        Message = "An active household already uses this name."
                    }),
                _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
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

    private static HouseholdRole? ParseManageableRole(string? value) => value switch
    {
        "Member" => HouseholdRole.Member,
        "Administrator" => HouseholdRole.Administrator,
        _ => null
    };

    public record LeaveHouseholdRequest(string? ExpectedRole);

    public record RemoveMemberRequest(string? ExpectedRole);

    public record ChangeMemberRoleRequest(string? ExpectedRole, string? Role);

    public record CreateHouseholdRequest(string? Name);

    public record RenameHouseholdRequest(string? Name);

    public record DeleteHouseholdRequest(string? ConfirmationName);
}