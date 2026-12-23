# Household invitation design

## Recipient and permissions

Invitations are created for an existing active household by an active owner or administrator. They grant only the Member role on acceptance. Owners may promote members through a separately authorized membership-management operation in a later milestone.

An invitation can target a normalized email address, a canonical international phone number (E.164), or both. If both are specified, both must match verified contact information before acceptance. A manually forwarded link is not proof of ownership of either contact method.

New account registration will require both an email address and a phone number. Existing development accounts are not changed by the invitation schema. Verified email remains required for sign-in; phone sign-in and recovery must not be enabled for unverified numbers. Account-level contact normalization, uniqueness, verification and recovery require separate implementation and testing, including prevention of unverified address or phone-number squatting.

## Lifecycle

- Default lifetime: 48 hours; configurable from one hour to seven days.
- Generate the token with a cryptographically secure random generator. Store only its SHA-256 hash; the raw token is returned once and must never be logged or committed.
- Use a single acceptance transaction for verified recipient checks, invitation consumption and membership creation. Repeated or concurrent acceptance must never add extra memberships.
- Reject expired, revoked, accepted and unauthorized invitations. Recheck the household's active status and the issuer's permission at acceptance.
- Creation and revocation require authenticated authorization and CSRF protection. Acceptance must not expose private invitation information to unrelated users.
- Private links can initially be copied and sent using an existing email or messaging app. Automatic email/SMS delivery and independent verification are separate capabilities; no paid service is required for the database foundation.

## Database foundation

The invitation table stores the household ID, creator ID, optional normalized email and phone, token hash, creation/expiration times, and optional paired accepted/revoked timestamps and responsible user IDs. Database constraints enforce recipient presence, canonical phone format, hash shape and uniqueness, expiration bounds and mutually exclusive terminal states.

The database foundation and invitation management API support issuance, listing and revocation; recipient verification, account registration, acceptance and new login methods remain disabled until implemented. Treat invitation contact information as private data. Define expiration cleanup, account deletion behavior, audit logging and backup retention before production use.

## Invitation management API

All methods require an authenticated active owner or administrator of the specified active household. Inaccessible or deleted households return 404; regular members cannot manage invitations. The API uses no-store responses, CSRF validation for changes, and IP-based request throttling.

| Method and path | Behavior |
|---|---|
| GET /api/households/{id}/invitations | List summaries with state and expiration, never the token or token hash |
| POST /api/households/{id}/invitations | Create using at least one of email or phoneNumber, optionally lifetimeHours; return the raw token exactly once |
| POST /api/households/{id}/invitations/{invitationId}/revoke | Revoke a pending invitation |

Invitation tokens are 32 cryptographically random bytes represented as base64url text; the database stores the uppercase SHA-256 digest of that text. The management interface will eventually create private share links without placing tokens in logged request paths or query strings. Neither invitation creation nor viewing proves control of the contact information.

Multiple pending invitations are possible for now; each token has independent expiration and revocation state. Acceptance must ensure a single membership and revalidate issuer/recipient authorization. Paid messaging, automated recipient verification and invitation acceptance are not part of this API increment.

## Contact verification foundation

The shared identity contact policy normalizes email using the existing Identity lookup normalizer and requires canonical E.164 phone numbers. Invitation creation uses that same policy. Recipient matching requires an existing account with a confirmed value for every contact specified on the invitation. A syntactically valid value is not evidence of ownership. This policy is only a prerequisite for future invitation acceptance, not an authorization decision by itself.

The delivery abstraction separates email and SMS providers from account and invitation state. No production sender, account registration endpoint, verification challenge endpoint or invitation acceptance endpoint is enabled by this increment. No account confirmation flags or existing sign-in requirements are changed. Development tests may use an in-memory fake sender; never return verification secrets from public API responses or log them, even when running in development.

Before enabling verification:

- Decide how each channel delivers a verification challenge. A fake sender is suitable for automated tests only; forwarding an invitation does not verify a contact.
- Bind each challenge to its intended account, destination, purpose and expiry. Enforce single use, attempt limits, resend limits and abuse protection; invalidate superseded challenges.
- Use existing ASP.NET Core Identity protections where possible and review persistent challenge state before implementing it. Keep any verification secrets and provider credentials out of source control and logs.
- Enforce uniqueness of verified contact claims under concurrent verification, without letting unverified claims permanently reserve another person's address or number. Define account recovery and contact-change behavior before enabling phone sign-in.
- Recheck the confirmed contact values inside the acceptance transaction, alongside issuer permissions, household state and invitation validity. A verified contact is necessary but not sufficient to authorize membership.


## Invitation acceptance service

The backend-only `HouseholdInvitationService.AcceptAsync` requires the caller to supply the authenticated principal's user ID, not an ID from request data. It verifies that the account is active, password-backed and email-confirmed, and that every targeted contact matches a verified value. The exact invitation token is hashed for lookup. Both active account rows are locked in database UUID order before rechecking the issuer's active owner/administrator membership, active household and invitation. Expiration, revocation or prior acceptance prevent consumption.

Acceptance consumes the invitation and creates an active Member membership in one transaction. The existing household-name duplicate check also applies to the recipient at acceptance. A standard invitation leaves every existing membership unchanged, including inactive or revoked memberships; reinstatement requires a separate explicit invitation. The household summary is returned only after successful acceptance. The service is exposed through the authenticated acceptance endpoint described below; a token-sharing URL is still not introduced.


## Invitation acceptance API

`POST /api/household-invitations/accept` requires a normal authenticated session and the existing antiforgery token. Send only `{"token":"…"}` in the JSON body. Recipient identity comes from the authenticated principal, not request data. A successful response is the new household summary (200); unavailable invitations return 404 without recipient information, and an existing membership or duplicate household name returns 409 only after verified recipient matching. All responses are no-store. The route uses the same IP limit as invitation management, and accepts a bounded request body. New-account enrollment remains separately gated until delivery and maintenance are configured.


## Invitation management interface

Owners and administrators can expand **Manage invitations** within the selected household on the management page. They may enter either contact or both, select the expiration in hours (1–168, default 48), and create an invitation. The one-time code is shown in a read-only field, with an explicit copy action and manual-copy fallback. It is discarded on Done, closing the panel, switching households, loss of permission, or revocation. Only summaries (status, targeted contacts, expiration) are subsequently fetched. The code and invitation summaries are not persisted to browser storage. The interface also provides a private share URL. Closing the panel discards both representations.

The panel loads invitations on opening, supports refresh and explicit revocation confirmation, uses the browser's current timezone for displayed dates, and inherits the navy-and-cream theme tokens. Members do not see the management controls; the server remains authoritative. In-progress invitation mutations temporarily disable household switching and other management actions. Reads are cancelled when the panel is destroyed; an interrupted create may already have succeeded on the server and should be reconciled by refreshing the list, revoking the inaccessible code and issuing a new one.

## Recipient invitation links

Share URLs use the application base address and the route `/invite#token=…`. The fragment is not sent with HTTP requests. The recipient page reads the fragment, replaces the current history entry without it, and retains the token only in component memory. A refresh or leaving the page requires reopening the original link or entering its code. Do not log, analyze, or persist invitation URLs; anyone with access to a shared message may see the link. Localhost links are only useful on the same machine. Use the reachable HTTPS application address for deployment.

Existing users can sign in directly on the invitation page, switch accounts if needed, and explicitly accept. The server remains responsible for verified contact matching, expiration, membership authorization and single use. After acceptance, the selected household ID (not the invitation token) is saved using the existing per-user selection service. New-account enrollment UI and production email/SMS delivery remain separate work.

## Reinstatement invitations

GET /api/households/{id}/invitations/former-members returns eligible revoked
membership identifiers, display names and previous roles only. POST
/api/households/{id}/invitations/reinstate/{targetId} accepts the usual email
and/or phone target and optional lifetime. Owners can invite any eligible
former member; administrators can invite only former regular Members.
The caller supplies a known verified contact, rather than learning the
former member's private contact information from the directory.

Creation verifies current management permission, the revoked membership,
a removal audit event and a matching verified contact. The invitation
references the latest unconsumed removal event. A reinstatement invitation
is only for an existing account and cannot begin a new registration.
The recipient uses the existing authenticated acceptance endpoint;
the exact target account, removal event, current issuer permission, expiry,
verified contacts and duplicate-name check must all pass. Acceptance restores
the same membership as Member, preserving its original join timestamp.
It consumes the invitation atomically and revokes competing invitations
for that removal. A filtered unique index permits only one accepted
invitation per removal event. Accepted reinstatement invitations record
issuer, recipient, removal event and acceptance time as durable audit
history. Older ordinary invitations and older reinstatement invitations
cannot reverse a new revocation. The manager list and create APIs mark
reinstatement invitations using isReinstatement. The Manage invitations panel includes an
on-demand Former members directory. Select Invite back, supply a known verified
contact and create a targeted invitation using the existing one-time link and
code workflow. Switching invitation targets clears contact drafts. Refresh the
former-member and invitation lists after acceptance. The recipient signs in with
the existing account and explicitly accepts the invitation; the UI distinguishes
a membership conflict from a duplicate household name.
