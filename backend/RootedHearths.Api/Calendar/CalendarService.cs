using Microsoft.EntityFrameworkCore;
using RootedHearths.Api.Data;

namespace RootedHearths.Api.Calendar;

public enum CalendarStatus { Success, NotFound, InvalidInput, Conflict, RangeTooLarge, Forbidden }

public sealed record CalendarResult(
    CalendarStatus Status, CalendarEventDto? Event = null,
    IReadOnlyList<CalendarEventDto>? Events = null);

public sealed class CalendarService(RootedHearthsDbContext database, TimeProvider clock)
{
    private const int MaxEvents = 500;

    // Lock the exact authorized membership and household in the same transaction
    // as the event operation. Revocation and household deletion use these rows too.
    private async Task<CalendarResult> WithAccessAsync(
        Guid userId, Guid householdId, Func<Task<CalendarResult>> action,
        CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty || householdId == Guid.Empty)
            return new(CalendarStatus.NotFound);

        await using var transaction = await database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, cancellationToken);

        var memberships = await database.HouseholdMemberships.FromSqlInterpolated(
            $"""
            SELECT m.* FROM household_memberships AS m
            INNER JOIN households AS h ON h.id = m.household_id
            WHERE m.user_id = {userId} AND m.household_id = {householdId}
                AND m.status = 'Active' AND h.deleted_at_utc IS NULL
            FOR UPDATE OF h, m
            """).AsNoTracking().ToListAsync(cancellationToken);
        if (memberships.Count != 1)
            return new(CalendarStatus.NotFound);

        try
        {
            var result = await action();
            if (result.Status == CalendarStatus.Success)
                await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (DbUpdateConcurrencyException)
        {
            return new(CalendarStatus.Conflict);
        }
    }

    // All event reads/writes, including recovery, start with the same
    // visibility predicate, after WithAccessAsync establishes membership.
    // Unknown values fail closed; household roles never bypass privacy.
    private IQueryable<CalendarEvent> VisibleEvents(Guid userId, Guid householdId) =>
        database.CalendarEvents.Where(item => item.HouseholdId == householdId
            // Until the series API is implemented, ordinary endpoints must
            // not expose or accidentally mutate stored series anchors.
            && item.RecurrenceFrequency == null
            && (item.Visibility == CalendarEventVisibility.Shared
                || (item.Visibility == CalendarEventVisibility.Private
                    && item.CreatedByUserId == userId)));

    public Task<CalendarResult> ListAsync(Guid userId, Guid householdId,
        CalendarRange? range, bool deleted, CancellationToken cancellationToken) =>
        WithAccessAsync(userId, householdId, async () =>
        {
            if (range is null)
                return new(CalendarStatus.InvalidInput);

            // Every interval is half-open. Include events that began before the
            // requested window but overlap it, not just events starting inside it.
            var items = await VisibleEvents(userId, householdId).AsNoTracking()
                .Where(item => (deleted ? item.DeletedAtUtc != null : item.DeletedAtUtc == null)
                    && ((item.IsAllDay && item.StartDate < range.EndDateExclusive
                            && item.EndDateExclusive > range.StartDate)
                        || (!item.IsAllDay && item.StartsAtUtc < range.EndsAtUtc
                            && item.EndsAtUtc > range.StartsAtUtc)))
                .OrderBy(item => item.StartDate).ThenBy(item => item.StartsAtUtc)
                .ThenBy(item => item.Id).Take(MaxEvents + 1).ToListAsync(cancellationToken);
            if (items.Count > MaxEvents)
                return new(CalendarStatus.RangeTooLarge);
            return new(CalendarStatus.Success, Events: items.Select(ToDto).ToList());
        }, cancellationToken);

    public Task<CalendarResult> GetAsync(Guid userId, Guid householdId, Guid eventId,
        CancellationToken cancellationToken) =>
        WithAccessAsync(userId, householdId, async () =>
        {
            var item = await VisibleEvents(userId, householdId).AsNoTracking().SingleOrDefaultAsync(
                item => item.Id == eventId
                    && item.DeletedAtUtc == null, cancellationToken);
            return item is null ? new(CalendarStatus.NotFound) : new(CalendarStatus.Success, ToDto(item));
        }, cancellationToken);

    public Task<CalendarResult> CreateAsync(Guid userId, Guid householdId,
        CalendarEventRequest request, CancellationToken cancellationToken) =>
        WithAccessAsync(userId, householdId, async () =>
        {
            var now = CalendarValidation.NormalizeInstant(clock.GetUtcNow());
            var item = new CalendarEvent
            {
                HouseholdId = householdId, CreatedByUserId = userId,
                CreatedAtUtc = now, UpdatedAtUtc = now
            };
            if (request.ExpectedRevision is not null || !CalendarValidation.TryApply(item, request))
                return new(CalendarStatus.InvalidInput);
            database.CalendarEvents.Add(item);
            await database.SaveChangesAsync(cancellationToken);
            return new(CalendarStatus.Success, ToDto(item));
        }, cancellationToken);

    public Task<CalendarResult> EditAsync(Guid userId, Guid householdId, Guid eventId,
        CalendarEventRequest request, CancellationToken cancellationToken) =>
        MutateAsync(userId, householdId, eventId, request.ExpectedRevision,
            false, item =>
            {
                var visibility = request.Visibility ?? item.Visibility;
                if (!CalendarEventVisibility.IsAllowed(visibility))
                    return CalendarStatus.InvalidInput;
                if (visibility != item.Visibility && item.CreatedByUserId != userId)
                    return CalendarStatus.Forbidden;
                return CalendarValidation.TryApply(item, request)
                    ? CalendarStatus.Success : CalendarStatus.InvalidInput;
            }, cancellationToken);

    public Task<CalendarResult> DeleteAsync(Guid userId, Guid householdId, Guid eventId,
        long expectedRevision, CancellationToken cancellationToken) =>
        MutateAsync(userId, householdId, eventId, expectedRevision, false, item =>
        {
            item.DeletedAtUtc = item.UpdatedAtUtc;
            item.DeletedByUserId = userId;
            return CalendarStatus.Success;
        }, cancellationToken);

    public Task<CalendarResult> RestoreAsync(Guid userId, Guid householdId, Guid eventId,
        long expectedRevision, CancellationToken cancellationToken) =>
        MutateAsync(userId, householdId, eventId, expectedRevision, true, item =>
        {
            item.DeletedAtUtc = null;
            item.DeletedByUserId = null;
            return CalendarStatus.Success;
        }, cancellationToken);

    private Task<CalendarResult> MutateAsync(Guid userId, Guid householdId, Guid eventId,
        long? expectedRevision, bool deleted, Func<CalendarEvent, CalendarStatus> mutate,
        CancellationToken cancellationToken) =>
        WithAccessAsync(userId, householdId, async () =>
        {
            if (expectedRevision is null or < 1)
                return new(CalendarStatus.InvalidInput);

            var item = await VisibleEvents(userId, householdId).SingleOrDefaultAsync(
                item => item.Id == eventId
                    && (deleted ? item.DeletedAtUtc != null : item.DeletedAtUtc == null),
                cancellationToken);
            if (item is null)
                return new(CalendarStatus.NotFound);
            if (item.Revision != expectedRevision || item.Revision == long.MaxValue)
                return new(CalendarStatus.Conflict);

            var now = CalendarValidation.NormalizeInstant(clock.GetUtcNow());
            item.UpdatedAtUtc = now > item.UpdatedAtUtc ? now : item.UpdatedAtUtc;
            var status = mutate(item);
            if (status != CalendarStatus.Success)
                return new(status);
            item.Revision++;
            await database.SaveChangesAsync(cancellationToken);
            return new(CalendarStatus.Success, ToDto(item));
        }, cancellationToken);

    private static CalendarEventDto ToDto(CalendarEvent item) => new(
        item.Id, item.HouseholdId, item.Title, item.Description, item.Location,
        item.IsAllDay, item.StartsAtUtc, item.EndsAtUtc, item.TimeZoneId,
        item.StartDate, item.EndDateExclusive, item.CreatedByUserId,
        item.CreatedAtUtc, item.UpdatedAtUtc, item.Revision, item.DeletedAtUtc, item.Color, item.Visibility);
}
