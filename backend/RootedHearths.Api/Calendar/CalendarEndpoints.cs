using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;

namespace RootedHearths.Api.Calendar;

public sealed class CalendarEndpointMarker { }

public static class CalendarEndpoints
{
    public const string RateLimitPolicy = "household-calendar";

    public static void MapRootedHearthsCalendar(this WebApplication app)
    {
        var calendar = app.MapGroup("/api/households/{id:guid}/calendar/events")
            .RequireAuthorization().RequireRateLimiting(RateLimitPolicy)
            .WithMetadata(new CalendarEndpointMarker());

        calendar.MapGet("", async (Guid id,
            string? startsAtUtc, string? endsAtUtc, string? startDate, string? endDateExclusive,
            bool? deleted, HttpContext context, CalendarService service, CancellationToken ct) =>
        {
            if (!TryUser(context, out var userId)) return Results.Unauthorized();
            var range = CalendarValidation.ParseRange(startsAtUtc, endsAtUtc, startDate, endDateExclusive);
            return Respond(await service.ListAsync(userId, id, range, deleted == true, ct));
        });

        calendar.MapGet("/{eventId:guid}", async (Guid id, Guid eventId,
            HttpContext context, CalendarService service, CancellationToken ct) =>
        {
            if (!TryUser(context, out var userId)) return Results.Unauthorized();
            return Respond(await service.GetAsync(userId, id, eventId, ct));
        });

        calendar.MapPost("", async (Guid id, CalendarEventRequest request,
            HttpContext context, IAntiforgery antiforgery, CalendarService service, CancellationToken ct) =>
        {
            if (!TryUser(context, out var userId)) return Results.Unauthorized();
            if (!await ValidCsrf(context, antiforgery)) return Results.BadRequest("Invalid security token.");
            var result = await service.CreateAsync(userId, id, request, ct);
            return result.Status == CalendarStatus.Success && result.Event is { } created
                ? Results.Created($"/api/households/{id}/calendar/events/{created.Id}", created)
                : Respond(result);
        });

        calendar.MapPut("/{eventId:guid}", async (Guid id, Guid eventId, CalendarEventRequest request,
            HttpContext context, IAntiforgery antiforgery, CalendarService service, CancellationToken ct) =>
        {
            if (!TryUser(context, out var userId)) return Results.Unauthorized();
            if (!await ValidCsrf(context, antiforgery)) return Results.BadRequest("Invalid security token.");
            return Respond(await service.EditAsync(userId, id, eventId, request, ct));
        });

        // Explicit POST actions carry the expected revision in a JSON body
        // without relying on intermediaries to support a DELETE request body.
        calendar.MapPost("/{eventId:guid}/delete", async (Guid id, Guid eventId, CalendarRevisionRequest request,
            HttpContext context, IAntiforgery antiforgery, CalendarService service, CancellationToken ct) =>
        {
            if (!TryUser(context, out var userId)) return Results.Unauthorized();
            if (!await ValidCsrf(context, antiforgery)) return Results.BadRequest("Invalid security token.");
            return Respond(await service.DeleteAsync(userId, id, eventId, request.ExpectedRevision, ct));
        });

        calendar.MapPost("/{eventId:guid}/restore", async (Guid id, Guid eventId, CalendarRevisionRequest request,
            HttpContext context, IAntiforgery antiforgery, CalendarService service, CancellationToken ct) =>
        {
            if (!TryUser(context, out var userId)) return Results.Unauthorized();
            if (!await ValidCsrf(context, antiforgery)) return Results.BadRequest("Invalid security token.");
            return Respond(await service.RestoreAsync(userId, id, eventId, request.ExpectedRevision, ct));
        });
        // Explicit opt-in occurrence/series API. Existing clients keep their
        // ordinary-event routes and never receive synthetic editable IDs.
        var recurrence = app.MapGroup("/api/households/{id:guid}/calendar")
            .RequireAuthorization().RequireRateLimiting(RateLimitPolicy)
            .WithMetadata(new CalendarEndpointMarker());

        recurrence.MapGet("/occurrences", async (Guid id,
            string? startsAtUtc, string? endsAtUtc, string? startDate, string? endDateExclusive,
            bool? deleted, HttpContext context, CalendarService service, CancellationToken ct) =>
        {
            if (!TryUser(context, out var userId)) return Results.Unauthorized();
            var range = CalendarValidation.ParseRange(startsAtUtc, endsAtUtc, startDate, endDateExclusive);
            return Respond(await service.ListOccurrencesAsync(userId, id, range, deleted == true, ct));
        });

        // Whole-series operations target only anchor IDs and anchor revisions.
        // There is intentionally no single-occurrence mutation endpoint yet.
        recurrence.MapGet("/series/{seriesId:guid}", async (Guid id, Guid seriesId,
            HttpContext context, CalendarService service, CancellationToken ct) =>
        {
            if (!TryUser(context, out var userId)) return Results.Unauthorized();
            return Respond(await service.GetSeriesAsync(userId, id, seriesId, ct));
        });

        recurrence.MapPost("/series", async (Guid id, CalendarSeriesRequest request,
            HttpContext context, IAntiforgery antiforgery, CalendarService service, CancellationToken ct) =>
        {
            if (!TryUser(context, out var userId)) return Results.Unauthorized();
            if (!await ValidCsrf(context, antiforgery)) return Results.BadRequest("Invalid security token.");
            var result = await service.CreateSeriesAsync(userId, id, request, ct);
            return result.Status == CalendarStatus.Success && result.Series is { } created
                ? Results.Created($"/api/households/{id}/calendar/series/{created.Anchor.Id}", created)
                : Respond(result);
        });

        recurrence.MapPut("/series/{seriesId:guid}", async (Guid id, Guid seriesId,
            CalendarSeriesRequest request, HttpContext context, IAntiforgery antiforgery,
            CalendarService service, CancellationToken ct) =>
        {
            if (!TryUser(context, out var userId)) return Results.Unauthorized();
            if (!await ValidCsrf(context, antiforgery)) return Results.BadRequest("Invalid security token.");
            return Respond(await service.EditSeriesAsync(userId, id, seriesId, request, ct));
        });

        recurrence.MapPost("/series/{seriesId:guid}/delete", async (Guid id, Guid seriesId,
            CalendarRevisionRequest request, HttpContext context, IAntiforgery antiforgery,
            CalendarService service, CancellationToken ct) =>
        {
            if (!TryUser(context, out var userId)) return Results.Unauthorized();
            if (!await ValidCsrf(context, antiforgery)) return Results.BadRequest("Invalid security token.");
            return Respond(await service.DeleteSeriesAsync(userId, id, seriesId, request.ExpectedRevision, ct));
        });

        recurrence.MapPost("/series/{seriesId:guid}/restore", async (Guid id, Guid seriesId,
            CalendarRevisionRequest request, HttpContext context, IAntiforgery antiforgery,
            CalendarService service, CancellationToken ct) =>
        {
            if (!TryUser(context, out var userId)) return Results.Unauthorized();
            if (!await ValidCsrf(context, antiforgery)) return Results.BadRequest("Invalid security token.");
            return Respond(await service.RestoreSeriesAsync(userId, id, seriesId, request.ExpectedRevision, ct));
        });
    }

    private static bool TryUser(HttpContext context, out Guid userId) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out userId)
        && userId != Guid.Empty;

    private static async Task<bool> ValidCsrf(HttpContext context, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(context);
            return true;
        }
        catch (AntiforgeryValidationException)
        {
            return false;
        }
    }

    private static IResult Respond(CalendarResult result) => result.Status switch
    {
        CalendarStatus.Success when result.Occurrences is not null => Results.Ok(result.Occurrences),
        CalendarStatus.Success when result.Series is not null => Results.Ok(result.Series),
        CalendarStatus.Success when result.Events is not null => Results.Ok(result.Events),
        CalendarStatus.Success when result.Event is not null => Results.Ok(result.Event),
        CalendarStatus.NotFound => Results.NotFound(),
        CalendarStatus.Forbidden => Results.StatusCode(StatusCodes.Status403Forbidden),
        CalendarStatus.InvalidInput => Results.BadRequest("Invalid calendar event or date range."),
        CalendarStatus.Conflict => Results.Conflict("The event changed. Refresh and try again."),
        CalendarStatus.RangeTooLarge => Results.UnprocessableEntity("Too many events. Choose a smaller date range."),
        CalendarStatus.InvalidSeries => Results.UnprocessableEntity("A recurring series could not be expanded."),
        _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
    };
}
