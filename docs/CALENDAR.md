# Shared calendar

## Storage foundation

The initial calendar is household-shared, with a separate event ID for each
record. Personal visibility, recurrence, source metadata, colors and external
calendar subscriptions will be implemented explicitly in later increments.
No API or UI is exposed by this foundation.

- A timed event stores UTC start/end instants and its original IANA time-zone
  identifier. Future API validation must reject unknown zones and normalize
  incoming instants to UTC. Clients convert instants to the current device
  zone for display.
- An all-day event stores date-only start and exclusive end values; a one-day
  event ends the following date. These dates never shift with device time zones.
- The two event shapes are mutually exclusive. Database checks reject blank
  titles, missing bounds, nonpositive durations, invalid revisions and
  inconsistent deletion state.
- Each event references its household and creator membership. Deletion
  records the responsible membership and UTC timestamp. Composite foreign
  keys reject cross-household creator/deleter references.
- Revision is an EF concurrency token; the API must increment it on every
  successful mutation and reject stale revisions. Timestamps and actor IDs
  must be server controlled.
- Active timed and all-day lookups have separate filtered indexes.

## Security boundary for the next increment

Database foreign keys establish structural membership, not authorization.
Every future list, read, mutation, restore and real-time subscription must
check the authenticated user's current active membership and the household's
nondeleted status. Do not accept the active household preference, a caller-
supplied actor ID or a historical membership as proof of authorization.
Always scope queries by household ID and exclude soft-deleted rows unless an
authorized recovery operation explicitly requests them. External sources and
their credentials will be modeled separately; no feed URLs or tokens belong
in calendar event records.

The initial schema is additive; generate and review the EF migration before
updating the development database.
