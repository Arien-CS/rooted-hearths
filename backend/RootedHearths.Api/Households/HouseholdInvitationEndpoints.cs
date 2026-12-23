using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;

namespace RootedHearths.Api.Households;

public static class HouseholdInvitationEndpoints
{
    public const string RateLimitPolicy = "household-invitations";

    public static void MapRootedHearthsHouseholdInvitations(this WebApplication app)
    {
        var invitations = app.MapGroup("/api/households/{id:guid}/invitations")
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicy);

        invitations.MapGet("", async (
            Guid id,
            HttpContext context,
            HouseholdInvitationService service,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";

            if (!TryGetUserId(context, out var userId))
            {
                return Results.Unauthorized();
            }

            var result = await service.ListAsync(userId, id, cancellationToken);

            return result.Status == InvitationOperationStatus.Success
                ? Results.Ok(result.Invitations)
                : Failure(result.Status);
        });

        invitations.MapPost("", async (
            Guid id,
            CreateInvitationRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            HouseholdInvitationService service,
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

            var result = await service.CreateAsync(
                userId, id, request.Email, request.PhoneNumber,
                request.LifetimeHours, cancellationToken);

            return result.Status == InvitationOperationStatus.Success
                ? Results.Json(result.Created, statusCode: StatusCodes.Status201Created)
                : Failure(result.Status);
        });

        invitations.MapGet("/former-members", async (
            Guid id, HttpContext context, HouseholdInvitationService service,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!TryGetUserId(context, out var userId))
                return Results.Unauthorized();
            var result = await service.ListFormerMembersAsync(userId, id, cancellationToken);
            return result.Status == InvitationOperationStatus.Success
                ? Results.Ok(result.Members) : Failure(result.Status);
        });

        invitations.MapPost("/reinstate/{targetId:guid}", async (
            Guid id, Guid targetId, CreateInvitationRequest request,
            HttpContext context, IAntiforgery antiforgery, HouseholdInvitationService service,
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

            var result = await service.CreateReinstatementAsync(userId, id, targetId,
                request.Email, request.PhoneNumber, request.LifetimeHours, cancellationToken);
            if (result.Status == InvitationOperationStatus.InvalidInput)
                return Results.BadRequest("Unable to create a reinstatement invitation for these details.");
            return result.Status == InvitationOperationStatus.Success
                ? Results.Json(result.Created, statusCode: StatusCodes.Status201Created)
                : Failure(result.Status);
        });

        invitations.MapPost("/{invitationId:guid}/revoke", async (
            Guid id,
            Guid invitationId,
            HttpContext context,
            IAntiforgery antiforgery,
            HouseholdInvitationService service,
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

            var status = await service.RevokeAsync(
                userId, id, invitationId, cancellationToken);

            return status == InvitationOperationStatus.Success
                ? Results.NoContent()
                : Failure(status);
        });

        // The recipient authenticates as themselves. Token is supplied only in
        // the body, and no caller-supplied user or household ID is trusted.
        app.MapPost("/api/household-invitations/accept", async (
            AcceptInvitationRequest request, HttpContext context,
            IAntiforgery antiforgery, HouseholdInvitationService service,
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

            var result = await service.AcceptAsync(userId, request.Token, cancellationToken);
            return result.Status switch
            {
                InvitationAcceptanceStatus.Accepted => Results.Ok(result.Household),
                InvitationAcceptanceStatus.MembershipExists => Results.Conflict("Membership already exists."),
                InvitationAcceptanceStatus.DuplicateName => Results.Conflict(
                    "You already belong to a household with this name."),
                _ => Results.NotFound()
            };
        })
        .RequireAuthorization()
        .RequireRateLimiting(RateLimitPolicy);
    }

    private static IResult Failure(InvitationOperationStatus status) => status switch
    {
        InvitationOperationStatus.NotFound => Results.NotFound(),
        InvitationOperationStatus.Forbidden => Results.StatusCode(StatusCodes.Status403Forbidden),
        InvitationOperationStatus.InvalidInput => Results.BadRequest(
            "Provide a valid email address or canonical E.164 phone number and a lifetime of 1 to 168 hours."),
        InvitationOperationStatus.Conflict => Results.Conflict("Invitation is no longer pending."),
        _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
    };

    private static bool TryGetUserId(HttpContext context, out Guid userId) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out userId)
        && userId != Guid.Empty;

    public sealed record AcceptInvitationRequest(string? Token)
    {
        public override string ToString() => nameof(AcceptInvitationRequest) + " (redacted)";
    }

    public record CreateInvitationRequest(string? Email, string? PhoneNumber, int? LifetimeHours);
}
