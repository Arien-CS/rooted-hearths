# Shared calendar

## Storage foundation

The calendar stores household-bound events with a separate event ID for each
record. The calendar API, day/week/month/agenda views, event creation, editing,
deletion, recovery, per-event colors and personal/shared visibility are
implemented. Recurrence storage and bounded calculation are implemented;
this increment exposes the whole-series API and combined occurrence list.
The recurrence editor, occurrence exceptions, source metadata, source defaults
and external calendar subscriptions remain later increments.

- A timed event stores UTC start/end instants and its original IANA time-zone
  identifier. The API rejects unknown zones and normalizes incoming instants
  to UTC. Clients convert instants to the current device
  zone for display.
- An all-day event stores date-only start and exclusive end values; a one-day
  event ends the following date. These dates never shift with device time zones.
- The two event shapes are mutually exclusive. Database checks reject blank
  titles, missing bounds, nonpositive durations, invalid revisions and
  inconsistent deletion state.
- Each event references its household and creator membership. Deletion
  records the responsible membership and UTC timestamp. Composite foreign
  keys reject cross-household creator/deleter references.
- Revision is an EF concurrency token; the API increments it on every
  successful mutation and rejects stale revisions. Timestamps and actor IDs
  are server controlled.
- Active timed and all-day lookups have separate filtered indexes.

## Security boundary

Database foreign keys establish structural membership, not authorization.
Every list, read, mutation, restore and future real-time subscription must
check the authenticated user's current active membership and the household's
nondeleted status. Do not accept the active household preference, a caller-
supplied actor ID or a historical membership as proof of authorization.
Always scope queries by household ID, apply the shared-or-creator visibility
predicate, and exclude soft-deleted rows unless an authorized recovery
operation explicitly requests them. External sources and
their credentials will be modeled separately; no feed URLs or tokens belong
in calendar event records.

The initial schema is additive; generate and review the EF migration before
updating the development database.


## HTTP API

All routes are relative to `/api/households/{id}/calendar/events`. All active
household roles (Owner, Administrator and Member) can create, edit, delete
and restore shared events. Private events require the creator's active membership. A revoked member or user outside the household
receives 404, including for a household that has been soft-deleted. A missing
session receives 401. The service locks the matching membership and household
within the event-operation transaction to coordinate with membership revocation
and household deletion. These locks serialize operations in the same household
for now; finer-grained coordination can be considered if needed.

| Method | Path | Description |
| --- | --- | --- |
| GET | / | List events overlapping the supplied interval |
| GET | /{eventId} | Read an active event |
| POST | / | Create; expectedRevision must be null or omitted |
| PUT | /{eventId} | Replace event details; supply expectedRevision |
| POST | /{eventId}/delete | Soft-delete; supply expectedRevision |
| POST | /{eventId}/restore | Restore; supply expectedRevision |

The list requires four query parameters: `startsAtUtc`, `endsAtUtc`
(explicit ISO 8601 offsets or UTC), `startDate`, `endDateExclusive`
(YYYY-MM-DD). Clients pass the visible date range and its corresponding
device-local UTC boundaries. Both intervals are half-open: an event
overlaps when its start is before the window end and its end is after
the window start. Up to 93 calendar dates and 94 elapsed days may be requested,
allowing for daylight-saving changes. Responses contain at most 500 events;
larger results return 422 rather than silently dropping events. Query with
`deleted=true` to list only recoverable events overlapping the interval.

Create/edit accepts title (1–160 characters after trimming), optional
description (4000) and location (300), isAllDay and exactly one event shape:
- Timed: startsAtUtc, endsAtUtc, timeZoneId (known IANA time-zone identifier);
  dates must be null or omitted. Offset timestamps are normalized to UTC
  microseconds before checking duration.
- All-day: startDate and endDateExclusive; instants and zone must be null or
  omitted.

The response exposes calendar details, original creator ID, server timestamps,
revision and deletion time. Clients do not control household IDs or actor IDs
in the body. Mutation requests require the existing antiforgery header.
Stale revisions return 409; retry only after refreshing the event. All
calendar endpoints use no-store response headers, a 32 KiB request limit
and a fixed-window IP rate limit (120 requests/minute).

Creation/deletion provenance, timestamps and revisions are stored. Full
append-only event mutation auditing, recurrence, external source metadata,
retention, pagination and SignalR subscriptions remain separate work.


## Calendar frontend

The guarded Calendar page is opened from the dashboard for an accessible
household. It revalidates the authenticated account and household list before
using the account-scoped remembered selection. Household switching remains
on Manage households. Server authorization is always authoritative.

The month grid displays the visible month with selectable days, a daily list
of overlapping events, and a separate agenda view listing each event once.
Date ranges are generated from device-local month boundaries (not a fixed
number of UTC hours). Date-only events use civil date keys; timed events
overlap local day boundaries and display in the device's time zone. Refresh
rechecks access, clears stale data and recomputes the current zone. A denied
request clears the selection and private calendar content. A failed list is
not displayed as an empty calendar.

The frontend service exposes create/edit/delete/restore operations with CSRF
refresh and revision parameters. The responsive
grid and agenda use existing theme tokens; on narrow screens day counts are
shown instead of truncated titles, with event details below the grid.


## Event creation

The New event button opens a responsive form for the selected calendar day.
Timed events default to 9:00–10:00 in the current device zone. The form
validates title and optional text lengths, dates and positive duration.
Nonexistent or ambiguous wall times at a DST transition are rejected for
now, rather than silently choosing an offset; a future editor can offer an
explicit offset choice. Timed events are sent as UTC instants with the device
zone recorded. All-day events use a user-friendly inclusive Last day input,
converted by civil-date arithmetic to the API's exclusive end; no time zone
conversion is applied to these dates.

Navigation and duplicate submissions are blocked while the editor is open
or a request is in flight. A confirmed create reloads the appropriate month
and selects the event's start day, including events outside the prior view.
Known validation/rate-limit failures preserve the draft. An ambiguous
network/server failure disables submission until the user closes the form
and reviews the refreshed month; no automatic POST retry occurs. This
reduces accidental duplicates, but is not server-side idempotency.
Authorization failure clears the editor and calendar data.

## Event editing

The Edit button in the selected-day list or agenda opens the same editor with
the event's current snapshot, including its revision. A title, location or
description change preserves the original time zone and exact UTC timestamps,
including seconds and fractional seconds not displayed by the minute-resolution
inputs. Changing a timed endpoint resolves the new device-local time and
records the device zone; an unchanged endpoint retains its exact instant.
New ambiguous or nonexistent wall times are still rejected. All-day dates
remain date-only, and converting between timed and all-day shapes clears the
inapplicable fields.

The existing authenticated, CSRF-protected PUT carries the snapshot revision;
the server, not the UI, decides whether the member can update it. A 409
conflict blocks further saves until the user reviews a refreshed calendar
and explicitly reopens the event. Network uncertainty uses the same review
flow; no automatic retries occur. A denied or missing target clears private
content and requires access revalidation. For an ambiguous edit 404, keep
the remembered preference until membership is rechecked, so a deleted event
does not itself cause a household switch. Successful updates reload the
server-authorized month and select the start day without duplicating the
event. The active month/agenda view is preserved on edit.

## Event deletion and recovery

Delete and Restore require explicit inline confirmation and the current
event snapshot revision. They use the existing authenticated, CSRF-protected
POST endpoints; the server enforces current membership and deletion state.
Buttons and navigation are disabled during confirmation/submission, except
for the confirmation and cancel controls (disabled during submission).
The server response must identify the same household and event, advance the
revision, and reflect the requested deletion state before reporting success.
Success reloads the visible date range rather than assuming the local copy is
authoritative. A conflict or uncertain response clears the current list
and requires a fresh fetch and confirmation; there is no automatic retry.
A missing event or denied access clears private content before revalidation.

The Deleted events view lists only recoverable events overlapping the selected
**scheduled month**, not the month of deletion. It uses the existing bounded
calendar query with `deleted=true`; navigating and refreshing operate in
the current view, and returning to the calendar reloads active events.
The original dates/times and deletion timestamp are shown in the device
zone, except date-only events retain their civil dates. Active and deleted
lists are filtered separately and never mixed. An all-months deletion-time
trash index, permanent deletion, retention, recurrence and real-time
synchronization remain future increments.


## Day and week views

Day displays the selected civil date and Week displays the Sunday-first
week containing that date, including days in adjacent months or years.
Each day separates all-day events from timed events in a chronological
schedule. Weekly sections stack on phones and use two columns on larger
screens; the editor and event actions are shared with the monthly and
agenda views. Each weekly day has an Add event shortcut that prefills that
date. Multi-day events appear on every overlapping day, with a single
inline confirmation tied to the clicked occurrence; writes still target
the one original event ID and revision.

Previous/next move by the effective day, week or month; Today resets the
selected civil date. Changing views keeps the selected date as the anchor.
Month and agenda share one interval, so toggling between them does not
refetch unnecessarily. Switching to day/week or navigating fetches a fresh
bounded interval with local midnight boundaries, including DST changes.
A saturated monthly list can be narrowed to week or day. Recovery continues
to use the scheduled month, and closing recovery returns to the previous
calendar view anchored on the selected date. Successful creation/editing
in day/week keeps the view and selects the event's start day.


## Event colors

Events store a named palette key, not a CSS string: `default`, `blue`,
`sage`, `rose`, `amber`, `violet`, or `teal`. The database migration
adds a required, length-limited color column with the existing theme accent
as its semantic default (`default`); existing events retain all other data.
A database check constraint and API validation reject unknown keys.

Create and edit accept an optional `color` field and include it in all
event responses. An omitted or null value preserves the existing color
(or the new-event default); explicitly specifying `default` resets it.
Color changes use the same household authorization, CSRF protection and
revision checks as other details. Delete and restore retain the color.
The editor offers named choices; display uses allowlisted CSS tokens,
readable theme text, a colored accent and a written color label on full
event cards. The month grid uses the accent on previews (compact mobile
counts remain unchanged). Unknown or missing response colors display
with the theme default.

User-specific and external-calendar default color preferences are separate
future work; custom themes may remap swatch tokens without rewriting
event records. Generate and review the additive `AddCalendarEventColors`
migration before applying it to the development database.

## Personal and shared visibility

The additive `AddCalendarEventVisibility` migration adds a required,
length-limited `visibility` column with a check constraint for `shared`
and `private`. All existing events remain shared. New events default to
shared, and the editor offers an explicit **Private — only me** choice.
Create/edit requests may omit visibility or send null to preserve the
entity default/current value; unknown keys are rejected. Responses return
visibility on both active and deleted events.

Private events remain associated with their original household. Only
their authenticated creator, while an active member of a nondeleted
household, can list, read, edit, delete or restore them. Owners and
administrators do not have an override. The service applies a common
database query predicate before ordering, counting/limiting results or
checking a target revision. A valid direct request for another user's
private event receives the same 404 as a missing event. The creator's
membership revocation also removes their access until reinstatement.

Shared events retain the existing collaborative permissions. Only an
event's creator can change its visibility (403 for a noncreator trying to
change a visible shared event); the creator ID never changes. Visibility
changes are explicit revisioned, CSRF-protected edits. Delete/restore
preserve visibility. Private cards, including recovery, display a written
label, with private-specific confirmation wording. The client also rejects
unknown visibility values and filters unexpectedly returned private events
belonging to another user, as defense in depth, never as the authorization
boundary.

Changing shared to private prevents future authorized reads but cannot
erase information another member already saw, including a previously
loaded view before refresh. This is application-level access control,
not end-to-end encryption against the server/database administrator.
There is no account-wide personal calendar independent of households yet.
Future dashboard aggregates, recurrence, export/import, reminders,
integration synchronization and SignalR messages must enforce the same
visibility rule, including counts, previews and notification contents.
Do not publish sensitive metadata through household-wide messages.

## Recurrence foundation and whole-series API

The additive `AddCalendarRecurrence` migration stores a nullable rule on the
existing event record: `recurrence_frequency` (daily, weekly, monthly or
yearly), `recurrence_interval` (1–366), optional `recurrence_count` (1–1000)
and optional `recurrence_until_date`. All four columns are null for ordinary
events; all existing data stays unchanged. Count and until are alternatives;
neither means indefinite repetition. Check constraints reject incomplete
rules, unknown frequencies, invalid bounds, simultaneous end conditions and
recurring durations exceeding 31 days. That duration limit applies only to
series, not existing ordinary events.

One event is the series anchor, retaining its household, creator, visibility,
color, revision, dates and time zone. No unbounded future event rows are
generated. The recurrence engine calculates occurrence spans without mutating
the anchor, assigning a stable identity composed of the series event ID and
the occurrence's original local start date. This permits a later exception
model without storing duplicated series metadata. The supported rules intentionally
repeat on the original weekday/day-of-month/month-and-day; arbitrary multiple
weekdays, nth-weekday rules and imported RRULE parsing are future enhancements.

Semantics:
- The first occurrence is the original anchor, included in the count.
- Repetitions use the original civil day and interval (not the viewer's
  device timezone). All-day events retain their original day span.
- Timed repetitions preserve the anchor's local start clock time, original
  zone and **elapsed duration**. The end clock time may differ if an event
  itself spans a daylight-saving transition. The first occurrence retains
  its exact original instants. Local anchor reconstruction uses the host's
  current rules for the recorded zone; explicit wall-clock storage for
  time-zone database rule changes may be added later.
- Missing calendar dates, such as February 30 for a monthly 30th or a
  February 29 in non-leap years, are skipped, not moved to a different date.
  Nonexistent local times in spring-forward gaps are also skipped. Skipped
  candidates do not consume the event count.
- Future ambiguous wall times choose the earlier instant; the original
  anchor's explicitly resolved instant is preserved. An until date is
  inclusive in the series' original civil calendar and cannot precede
  its anchor. Count is global from the anchor, not reset per query.
- Expansion uses the existing bounded half-open date/instant query window
  and includes occurrences that overlap it. Indefinite and until-limited
  series jump arithmetically near the window; count-limited series count
  valid occurrences from the anchor. It limits candidate examination and
  result count, returning a limit status rather than a partial list.
  The occurrence-list API additionally enforces a combined cap across all
  authorized series.

### Explicit series commands

These routes extend the existing API under
`/api/households/{id}/calendar`. Ordinary `/events` routes and their DTOs
remain unchanged and never return or mutate a series anchor.

| Method | Path | Description |
| --- | --- | --- |
| GET | /occurrences | List ordinary events and expanded series occurrences in a bounded range |
| POST | /series | Create a repeating series |
| GET | /series/{seriesId} | Read the active series anchor and rule |
| PUT | /series/{seriesId} | Replace the whole series using the current revision |
| POST | /series/{seriesId}/delete | Soft-delete the whole series |
| POST | /series/{seriesId}/restore | Restore the whole series |

POST and PUT series requests wrap the existing event request in `anchor`
and supply a complete `recurrence` rule. For example, create an all-day
weekly series with eight occurrences:

```json
{
  "anchor": {
    "title": "Fictional weekly chore",
    "isAllDay": true,
    "startDate": "2027-01-04",
    "endDateExclusive": "2027-01-05",
    "visibility": "shared",
    "color": "sage"
  },
  "recurrence": { "frequency": "weekly", "interval": 1, "count": 8 }
}
```

Use `untilDate` (YYYY-MM-DD) instead of `count`, or omit both for
indefinite repetition. Creation must omit the expected revision; edits
supply `anchor.expectedRevision` and the complete anchor and rule. Delete
and restore take the existing `{ "expectedRevision": 1 }` request shape.
Every successful series command returns `{ anchor, recurrence }`.
Creation returns 201 and a Location header for the series URL.

### Combined occurrence list

`GET /occurrences` accepts the exact same four half-open range parameters
and optional `deleted=true` as the ordinary events endpoint. Each item
contains the ordinary event DTO in `anchor`, a nullable `recurrence`
rule, a nullable original civil `originalStartDate`, an opaque `key`,
and the actual occurrence bounds (`startsAtUtc`, `endsAtUtc`, or
`startDate`, `endDateExclusive`). Render those outer bounds, not the
anchor's bounds; use the anchor ID and revision for an explicit series
command, never the occurrence key. Keys are stable across overlapping
requests while the series schedule is unchanged. Ordinary items have a
null rule and original start date. Results sort by date, instant and key
in the same all-day-first ordering as ordinary events.

Recovery returns matching deleted ordinary events and only one representative
occurrence per deleted series, so there is one whole-series restore target.
It is range-based on the scheduled occurrences, not deletion time; it is
not an unrestricted trash index.

Every route shares the existing membership/household locking, shared-or-
creator authorization, request rate limits and no-store behavior. Series
mutations also require CSRF protection and revision checks on edit/delete/
restore. Only the creator may change visibility. Private series cannot
contribute to another member's results or expansion limit. Expansion
is bounded to 500 visible display items, 500 candidate series, 20,000
candidate checks per series and 100,000 candidate checks per request.
Over-limit requests fail with 422 rather than returning a misleading
partial calendar. A highly populated household with old count-limited
series may reach the candidate limit even in a narrow window; optimized
expiry indexing is a future enhancement.

This increment is backend-only. The existing UI continues to work with
non-repeating events; a later increment will use the combined list and
provide a repeat selector and whole-series edit/delete controls.
Single-occurrence and future-only editing, exceptions, conversion between
ordinary and repeating events, notifications and recurrence import/export
are not included. No new migration is needed beyond the existing
`AddCalendarRecurrence` migration, which must already be applied.
