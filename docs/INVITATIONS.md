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
