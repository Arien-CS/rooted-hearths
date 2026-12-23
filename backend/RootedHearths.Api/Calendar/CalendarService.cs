using Microsoft.EntityFrameworkCore;
using RootedHearths.Api.Data;

namespace RootedHearths.Api.Calendar;

public enum CalendarStatus
{
    Success, NotFound, InvalidInput, Conflict, RangeTooLarge, Forbidden, InvalidSeries
}

public sealed record CalendarResult(
    CalendarStatus Status, CalendarEventDto? Event = null,
    IReadOnlyList<CalendarEventDto>? Events = null,
    CalendarSeriesDto? Series = null,
    IReadOnlyList<CalendarDisplayItemDto>? Occurrences = null);

public sealed class CalendarService(RootedHearthsDbContext database, TimeProvider clock)
{
    private const int MaxEvents = 500;
    private const int MaxSeriesCandidates = 500;
    private const int MaxExpansionChecks = 100_000;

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

    // Shared authorization boundary for ordinary events and recurring series.
    // Apply this before materializing, expanding, counting or checking a revision.
    private IQueryable<CalendarEvent> AuthorizedEvents(Guid userId, Guid householdId) =>
        database.CalendarEvents.Where(item => item.HouseholdId == householdId
            && (item.Visibility == CalendarEventVisibility.Shared
                || (item.Visibility == CalendarEventVisibility.Private
                    && item.CreatedByUserId == userId)));

    private IQueryable<CalendarEvent> VisibleEvents(Guid userId, Guid householdId, bool series = false) =>
        AuthorizedEvents(userId, householdId).Where(item =>
            series ? item.RecurrenceFrequency != null : item.RecurrenceFrequency == null);

    private static IQueryable<CalendarEvent> InDeletionState(
        IQueryable<CalendarEvent> query, bool deleted) =>
        query.Where(item => deleted ? item.DeletedAtUtc != null : item.DeletedAtUtc == null);

    private static IQueryable<CalendarEvent> OverlappingOrdinaryEvents(
        IQueryable<CalendarEvent> query, CalendarRange range) =>
        query.Where(item => (item.IsAllDay && item.StartDate < range.EndDateExclusive
                && item.EndDateExclusive > range.StartDate)
            || (!item.IsAllDay && item.StartsAtUtc < range.EndsAtUtc
                && item.EndsAtUtc > range.StartsAtUtc));

    private static IQueryable<CalendarEvent> Ordered(IQueryable<CalendarEvent> query) =>
        query.OrderBy(item => item.StartDate).ThenBy(item => item.StartsAtUtc).ThenBy(item => item.Id);

    public Task<CalendarResult> ListAsync(Guid userId, Guid householdId,
        CalendarRange? range, bool deleted, CancellationToken cancellationToken) =>
        WithAccessAsync(userId, householdId, async () =>
        {
            if (range is null)
                return new(CalendarStatus.InvalidInput);

            var records = InDeletionState(VisibleEvents(userId, householdId).AsNoTracking(), deleted);
            var items = await Ordered(OverlappingOrdinaryEvents(records, range))
                .Take(MaxEvents + 1).ToListAsync(cancellationToken);
            if (items.Count > MaxEvents)
                return new(CalendarStatus.RangeTooLarge);
            return new(CalendarStatus.Success, Events: items.Select(ToDto).ToList());
        }, cancellationToken);

    public Task<CalendarResult> ListOccurrencesAsync(Guid userId, Guid householdId,
        CalendarRange? range, bool deleted, CancellationToken cancellationToken) =>
        WithAccessAsync(userId, householdId, async () =>
        {
            if (range is null)
                return new(CalendarStatus.InvalidInput);

            var authorized = InDeletionState(AuthorizedEvents(userId, householdId).AsNoTracking(), deleted);
            var ordinary = await Ordered(OverlappingOrdinaryEvents(
                    authorized.Where(item => item.RecurrenceFrequency == null), range))
                .Take(MaxEvents + 1).ToListAsync(cancellationToken);
            if (ordinary.Count > MaxEvents)
                return new(CalendarStatus.RangeTooLarge);

            var items = ordinary.Select(item => ToDisplayItem(item, null, null, deleted)).ToList();

            // Conservatively filter out future anchors and UNTIL rules that
            // cannot overlap. A repeating event can extend at most 31 days
            // past its scheduled start; timed events also allow a UTC/civil
            // date cushion. COUNT expiry is evaluated by the engine (not
            // guessed from interval arithmetic, which would ignore skipped dates).
            var allDayFloor = DateOnly.FromDayNumber(Math.Max(1, range.StartDate.DayNumber
                - CalendarRecurrenceRule.MaxDurationDays + 1));
            var timedFloor = DateOnly.FromDayNumber(Math.Max(1,
                DateOnly.FromDateTime(range.StartsAtUtc.UtcDateTime).DayNumber
                - CalendarRecurrenceRule.MaxDurationDays - 1));

            var candidates = await Ordered(authorized.Where(item => item.RecurrenceFrequency != null
                    && ((item.IsAllDay && item.StartDate < range.EndDateExclusive
                            && (item.RecurrenceUntilDate == null || item.RecurrenceUntilDate >= allDayFloor))
                        || (!item.IsAllDay && item.StartsAtUtc < range.EndsAtUtc
                            && (item.RecurrenceUntilDate == null || item.RecurrenceUntilDate >= timedFloor)))))
                .Take(MaxSeriesCandidates + 1).ToListAsync(cancellationToken);
            if (candidates.Count > MaxSeriesCandidates)
                return new(CalendarStatus.RangeTooLarge);

            var remainingChecks = MaxExpansionChecks;
            foreach (var series in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (remainingChecks == 0)
                    return new(CalendarStatus.RangeTooLarge);
                if (!CalendarRecurrenceRule.TryRead(series, out var rule))
                    return new(CalendarStatus.InvalidSeries);

                // Recovery shows one command target per deleted series rather
                // than a separate restore button for every matching occurrence.
                var expansion = CalendarRecurrenceEngine.Expand(series, range,
                    limit: deleted ? CalendarRecurrenceEngine.MaxOccurrences : Math.Max(1, MaxEvents - items.Count),
                    candidateLimit: Math.Min(remainingChecks, CalendarRecurrenceEngine.MaxCandidateChecks),
                    cancellationToken: cancellationToken);
                remainingChecks -= expansion.CandidateChecks;
                if (expansion.Status == RecurrenceExpansionStatus.LimitExceeded)
                    return new(CalendarStatus.RangeTooLarge);
                if (expansion.Status != RecurrenceExpansionStatus.Success)
                    return new(CalendarStatus.InvalidSeries);

                var occurrences = deleted ? expansion.Occurrences.Take(1) : expansion.Occurrences;
                foreach (var occurrence in occurrences)
                {
                    if (items.Count == MaxEvents)
                        return new(CalendarStatus.RangeTooLarge);
                    items.Add(ToDisplayItem(series, rule, occurrence, deleted));
                }
            }

            return new(CalendarStatus.Success, Occurrences: items.OrderBy(item => item.StartDate)
                .ThenBy(item => item.StartsAtUtc).ThenBy(item => item.Key, StringComparer.Ordinal).ToList());
        }, cancellationToken);

    public Task<CalendarResult> GetAsync(Guid userId, Guid householdId, Guid eventId,
        CancellationToken cancellationToken) =>
        WithAccessAsync(userId, householdId, async () =>
        {
            var item = await VisibleEvents(userId, householdId).AsNoTracking().SingleOrDefaultAsync(
                item => item.Id == eventId && item.DeletedAtUtc == null, cancellationToken);
            return item is null ? new(CalendarStatus.NotFound) : new(CalendarStatus.Success, ToDto(item));
        }, cancellationToken);

    public Task<CalendarResult> GetSeriesAsync(Guid userId, Guid householdId, Guid seriesId,
        CancellationToken cancellationToken) =>
        WithAccessAsync(userId, householdId, async () =>
        {
            var item = await VisibleEvents(userId, householdId, series: true).AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == seriesId && item.DeletedAtUtc == null,
                    cancellationToken);
            return item is null ? new(CalendarStatus.NotFound) : SeriesResult(item);
        }, cancellationToken);

    public Task<CalendarResult> CreateAsync(Guid userId, Guid householdId,
        CalendarEventRequest request, CancellationToken cancellationToken) =>
        WithAccessAsync(userId, householdId,
            () => CreateCoreAsync(userId, householdId, request, null, cancellationToken), cancellationToken);

    public Task<CalendarResult> CreateSeriesAsync(Guid userId, Guid householdId,
        CalendarSeriesRequest request, CancellationToken cancellationToken) =>
        WithAccessAsync(userId, householdId, async () =>
        {
            if (request.Anchor is null || request.Recurrence is null)
                return new(CalendarStatus.InvalidInput);
            return await CreateCoreAsync(userId, householdId, request.Anchor, request.Recurrence, cancellationToken);
        }, cancellationToken);

    private async Task<CalendarResult> CreateCoreAsync(Guid userId, Guid householdId,
        CalendarEventRequest request, CalendarRecurrenceInput? recurrence, CancellationToken cancellationToken)
    {
        var now = CalendarValidation.NormalizeInstant(clock.GetUtcNow());
        var item = new CalendarEvent
        {
            HouseholdId = householdId, CreatedByUserId = userId,
            CreatedAtUtc = now, UpdatedAtUtc = now
        };
        if (request.ExpectedRevision is not null || !CalendarValidation.TryApply(item, request)
            || (recurrence is not null && !TryApplyRecurrence(item, recurrence)))
            return new(CalendarStatus.InvalidInput);
        database.CalendarEvents.Add(item);
        await database.SaveChangesAsync(cancellationToken);
        return recurrence is null ? new(CalendarStatus.Success, ToDto(item)) : SeriesResult(item);
    }

    public Task<CalendarResult> EditAsync(Guid userId, Guid householdId, Guid eventId,
        CalendarEventRequest request, CancellationToken cancellationToken) =>
        MutateAsync(userId, householdId, eventId, request.ExpectedRevision, false,
            item => ApplyEdit(item, userId, request, null), cancellationToken);

    public Task<CalendarResult> EditSeriesAsync(Guid userId, Guid householdId, Guid seriesId,
        CalendarSeriesRequest request, CancellationToken cancellationToken) =>
        MutateAsync(userId, householdId, seriesId, request.Anchor?.ExpectedRevision, false,
            item => request.Anchor is null || request.Recurrence is null
                ? CalendarStatus.InvalidInput : ApplyEdit(item, userId, request.Anchor, request.Recurrence),
            cancellationToken, series: true);

    private static CalendarStatus ApplyEdit(CalendarEvent item, Guid userId,
        CalendarEventRequest request, CalendarRecurrenceInput? recurrence)
    {
        var visibility = request.Visibility ?? item.Visibility;
        if (!CalendarEventVisibility.IsAllowed(visibility))
            return CalendarStatus.InvalidInput;
        if (visibility != item.Visibility && item.CreatedByUserId != userId)
            return CalendarStatus.Forbidden;

        // An invalid edit never reaches SaveChanges; the surrounding transaction
        // is not committed. All actual writes retain the original creator.
        return CalendarValidation.TryApply(item, request)
            && (recurrence is null || TryApplyRecurrence(item, recurrence))
            ? CalendarStatus.Success : CalendarStatus.InvalidInput;
    }

    private static bool TryApplyRecurrence(CalendarEvent item, CalendarRecurrenceInput request)
    {
        DateOnly? until = null;
        if (request.UntilDate is not null)
        {
            if (!CalendarValidation.TryDate(request.UntilDate, out var parsed))
                return false;
            until = parsed;
        }

        item.RecurrenceFrequency = request.Frequency;
        item.RecurrenceInterval = request.Interval;
        item.RecurrenceCount = request.Count;
        item.RecurrenceUntilDate = until;
        return CalendarRecurrenceEngine.IsValid(item);
    }

    public Task<CalendarResult> DeleteAsync(Guid userId, Guid householdId, Guid eventId,
        long expectedRevision, CancellationToken cancellationToken) =>
        ChangeDeletionAsync(userId, householdId, eventId, expectedRevision, false, false, cancellationToken);

    public Task<CalendarResult> RestoreAsync(Guid userId, Guid householdId, Guid eventId,
        long expectedRevision, CancellationToken cancellationToken) =>
        ChangeDeletionAsync(userId, householdId, eventId, expectedRevision, true, false, cancellationToken);

    public Task<CalendarResult> DeleteSeriesAsync(Guid userId, Guid householdId, Guid seriesId,
        long expectedRevision, CancellationToken cancellationToken) =>
        ChangeDeletionAsync(userId, householdId, seriesId, expectedRevision, false, true, cancellationToken);

    public Task<CalendarResult> RestoreSeriesAsync(Guid userId, Guid householdId, Guid seriesId,
        long expectedRevision, CancellationToken cancellationToken) =>
        ChangeDeletionAsync(userId, householdId, seriesId, expectedRevision, true, true, cancellationToken);

    private Task<CalendarResult> ChangeDeletionAsync(Guid userId, Guid householdId, Guid id,
        long expectedRevision, bool restore, bool series, CancellationToken cancellationToken) =>
        MutateAsync(userId, householdId, id, expectedRevision, restore, item =>
        {
            item.DeletedAtUtc = restore ? null : item.UpdatedAtUtc;
            item.DeletedByUserId = restore ? null : userId;
            return CalendarStatus.Success;
        }, cancellationToken, series);

    private Task<CalendarResult> MutateAsync(Guid userId, Guid householdId, Guid eventId,
        long? expectedRevision, bool deleted, Func<CalendarEvent, CalendarStatus> mutate,
        CancellationToken cancellationToken, bool series = false) =>
        WithAccessAsync(userId, householdId, async () =>
        {
            if (expectedRevision is null or < 1)
                return new(CalendarStatus.InvalidInput);

            var item = await InDeletionState(VisibleEvents(userId, householdId, series), deleted)
                .SingleOrDefaultAsync(item => item.Id == eventId, cancellationToken);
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
            return series ? SeriesResult(item) : new(CalendarStatus.Success, ToDto(item));
        }, cancellationToken);

    private static CalendarResult SeriesResult(CalendarEvent item) =>
        CalendarRecurrenceRule.TryRead(item, out var rule)
            ? new(CalendarStatus.Success, Series: new(ToDto(item), rule))
            : new(CalendarStatus.InvalidSeries);

    private static CalendarDisplayItemDto ToDisplayItem(CalendarEvent item,
        CalendarRecurrenceRule? rule, CalendarOccurrence? occurrence, bool deleted)
    {
        var anchor = ToDto(item);
        if (occurrence is null)
            return new($"event:{item.Id:D}", anchor, null, null,
                item.StartsAtUtc, item.EndsAtUtc, item.StartDate, item.EndDateExclusive);

        var key = deleted ? $"deleted-series:{item.Id:D}"
            : FormattableString.Invariant($"series:{item.Id:D}:{occurrence.OriginalStartDate:yyyy-MM-dd}");
        return new(key, anchor, rule, occurrence.OriginalStartDate, occurrence.StartsAtUtc,
            occurrence.EndsAtUtc, occurrence.StartDate, occurrence.EndDateExclusive);
    }

    private static CalendarEventDto ToDto(CalendarEvent item) => new(
        item.Id, item.HouseholdId, item.Title, item.Description, item.Location,
        item.IsAllDay, item.StartsAtUtc, item.EndsAtUtc, item.TimeZoneId,
        item.StartDate, item.EndDateExclusive, item.CreatedByUserId,
        item.CreatedAtUtc, item.UpdatedAtUtc, item.Revision, item.DeletedAtUtc, item.Color, item.Visibility);
}
