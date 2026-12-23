# Household management

The authenticated dashboard shows the active household and links to the household management page at `/households`. Household switching is available only on the management page; the dashboard shows the active household read-only and provides Manage households, Sign out and future application shortcuts. Management also handles creation, renaming, deletion and restoration. Both routes require an authenticated session.

## Access and lifecycle

| Operation | Owner | Administrator | Member |
|---|---|---|---|
| View active household | Yes | Yes | Yes |
| View active member directory | Yes | Yes | Yes |
| Rename | Yes | Yes | No |
| Manage invitations | Yes | Yes | No |
| Promote or demote another non-owner | Yes | No | No |
| Remove another Member | Yes | Yes | No |
| Remove another Administrator | Yes | No | No |
| Remove an Owner or self via removal endpoint | No | No | No |
| Voluntarily leave | Only if another active owner remains | Yes | Yes |
| Soft-delete | Yes | No | No |
| List recoverable deleted households | Yes | No | No |
| Restore | Yes | No | No |

All role checks apply only to active memberships. Missing or inaccessible household IDs return 404; an active member attempting an operation beyond their role receives 403.

The household creator becomes an active owner. Names are trimmed and compared case-insensitively against the acting user's active household list. This permits unrelated accounts to use the same name. The rule does not guarantee uniqueness across all members' lists; reassess it when invitations and multi-user management are implemented.

Deletion requires exact-name confirmation, records the responsible user and UTC timestamp, and preserves the household ID and memberships. Normal list, detail and rename operations exclude deleted households. Active owners may recover a household within 30 days, if no active household in their own list conflicts with the name. Expired records remain stored; permanent cleanup, retention policy and backup-aware deletion are not implemented.

The selected household ID is remembered per account in browser storage. It is revalidated against the server's authorized list on load. Missing or revoked selections fall back to an accessible household, or clear when none exist. Explicit successful logout clears the account's stored selection. This is a device-local preference, not a permission grant or cross-device synchronization mechanism.

## HTTP API

All endpoints below are under `/api/households`. Authenticated responses use no-store caching; mutations require CSRF validation.

| Method and path | Result |
|---|---|
| GET / | Active households for the caller |
| GET /{id} | Active household detail |
| GET /{id}/members | Active household member directory for an active member |
| PATCH /{id}/members/{userId}/role | Owner promotes/demotes an active non-owner using expectedRole and role |
| POST /{id}/members/{userId}/remove | Revoke another non-owner membership using expectedRole |
| POST /{id}/leave | Revoke the caller’s own membership using expectedRole |
| POST / | Create a household using a name |
| PATCH /{id} | Rename a household using a name |
| POST /{id}/delete | Soft-delete using confirmationName |
| GET /deleted | Recoverable deleted households owned by caller |
| POST /{id}/restore | Restore a household within its recovery window |

Owners and administrators can manage invitations for the selected household; the one-time code is not persisted in the browser. Recipient registration screens exist; production delivery, remaining member lifecycle mutations, broader audit logging and permanent retention cleanup remain planned. Do not expose real private household data until production security and recovery controls have been validated.

## Member directory

Every active member may view the directory of their selected active household. The backend authorizes the caller and fetches active, non-pending members in one database query. Anonymous requests return 401; missing, deleted or inaccessible households return 404. The response contains only user identifiers, display names, household roles, join timestamps and a caller indicator, never private email addresses, phone numbers, account credentials or verification state.

The directory loads explicitly on expansion and can be refreshed. Switching households or closing the panel destroys the component and discards its state. Revoked access is enforced on the next request; real-time revocation notification is not implemented yet. Member removal is available in the member directory; voluntary departure is available in household management; reinstatement is available via explicit backend invitations; ownership transfer remains a future mutation.

## Non-owner role management

Only an active Owner can change another active, non-pending member between Member and Administrator. Neither requested nor expected role may be Owner. The operation rejects self-changes and changes to any existing Owner, preserving every owner membership. Unknown roles, numeric enum values and unchanged role requests return 400; forbidden operations return 403; missing, deleted or inaccessible memberships return 404. A stale expected role returns 409. Successful changes return 204 and affect subsequent authorization checks even in an existing session.

Every mutation validates CSRF and derives the actor from the authenticated principal. A preliminary access check avoids locking unrelated accounts; authorization and target state are rechecked under database locks. Both account rows are locked in database UUID order before the household and membership rows, consistent with invitation acceptance. The role alone changes in a transaction. The expected-role guard prevents simultaneous submissions from the same snapshot from silently overwriting one another; it is not a full version counter.

The interface requires explicit confirmation, disables household switching during writes, and reloads the directory after success. Failed or ambiguous mutations clear stale display state and require refresh. The parent household selection is not a permission grant. Durable audit logging for role changes and real-time permission-change notifications remain planned.


## Member removal

Owners may remove active Members or Administrators. Administrators may remove
active Members only. Neither role can remove an Owner or themselves. The
server validates antiforgery, checks the acting user's membership, locks both
account rows in UUID order and the active household/membership rows, and
rechecks authorization before writing. ExpectedRole must be Member or
Administrator and must still match the target role. Success returns 204;
missing/inaccessible memberships return 404, forbidden actions 403, stale
roles 409 and malformed requests 400.

The transaction changes only the target membership status to Revoked and
inserts a durable household_member_removal_events record (household, actor,
target, prior role, UTC timestamp). Failed or concurrent duplicate removals
do not add audit records. Account, join timestamp, role, other households and
historical data remain intact. Subsequent authorized requests exclude the
revoked household even with the existing login session. An invitation cannot
reactivate the membership; an explicit reinstatement invitation is required.
Existing invitations issued by the removed manager fail their current issuer
authorization checks. The member directory offers Remove member only for eligible targets. A named
confirmation explains the loss of household access and preservation of the
account. The browser refreshes CSRF and sends the displayed expected role,
blocks concurrent writes and household switching, then reloads the directory
from the server. Ambiguous failure discards stale rows; a successful removal
followed by a failed refresh reports both outcomes. Client-side visibility
never replaces backend authorization. No real-time notification, audit viewer
or permanent retention policy is implemented.

## Voluntary departure

An authenticated active member can submit POST /{id}/leave with expectedRole
(Member, Administrator or Owner). The endpoint never accepts a target user ID:
the actor is derived from the authenticated session. CSRF validation is
required. Missing, deleted, inactive and revoked memberships return 404,
malformed expected roles return 400 and stale roles return 409. A sole active
Owner receives 403. Success returns 204.

Account and household/membership locks follow the existing order. A fresh
database query after acquiring the household lock checks for a different active,
non-pending owner. Simultaneous departures cannot leave a household ownerless.
Future ownership mutations must use the same household lock before checking or
changing ownership.

The membership status becomes Revoked, and a removal audit event is inserted
in the same transaction. Equal actor and target identifiers identify voluntary
departure, while distinct identifiers identify manager-initiated removal.
The existing audit constraint is extended to allow the Owner role only for
self-departure. Existing audit data is preserved. Prior role, account, historical
data and other household memberships are unchanged. Old invitations cannot
reactivate revoked memberships and invitations issued by departing managers
fail current issuer authorization. The management page provides a named Leave household confirmation for every
active role and explains the last-owner requirement for owners. Server-side
authorization remains authoritative. The client refreshes CSRF and submits the
expected role, blocks concurrent mutations, and reloads accessible households
after a successful or ambiguous departure. It closes stale panels and clears
saved selection before reloading, then saves the next accessible household
or leaves selection empty. If refresh fails, the page offers an explicit
retry without repeating the departure. Reinstatement requires explicit consent through a new targeted invitation; ownership transfer and real-time revocation remain future work.

## Membership reinstatement

Authorized managers can list eligible former members and issue an explicit
reinstatement invitation tied to a removal audit event. Owners can invite
former members of any role; administrators may invite former Members only.
No access changes until the original account accepts the new invitation.
The returning membership is always Member, preserving the same membership
record and original join time. Acceptance and its linked invitation audit
are atomic. See [Invitations](INVITATIONS.md) for API and security details.
In Manage invitations, expand Former members and choose Invite back. Enter
the known verified contact and share the one-time invitation link privately.
The directory does not expose contact details. Former members can accept only
with their existing account. Refresh the member directory and invitation lists
after acceptance to see the restored Member.
