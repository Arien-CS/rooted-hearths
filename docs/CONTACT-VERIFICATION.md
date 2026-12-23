# Contact verification challenges

The persistent challenge model and internal issuance and confirmation services are implemented. The internal verification service also enforces persisted account/destination budgets and records bounded audit events. Existing public registration and sign-in behavior is unchanged. No public verification endpoints or real delivery providers are enabled.

## Approved verification settings

- Email: verification link, valid for 30 minutes.
- Phone: six-digit code, valid for five minutes.
- Five failed attempts per challenge; a 60-second minimum resend cooldown.
- Verification challenges are single-use and provider-neutral. Real delivery is separate from automated tests; no paid provider is required to develop the application.

## Stored state

Each account has at most one current challenge per channel, with a newly generated ID on issuance. The destination is the normalized email or canonical E.164 phone. The record stores creation and expiration, failed attempts and mutually exclusive consumption/revocation timestamps. The database constrains the channel, lifetime, attempt bounds and terminal timestamp consistency. These rows do not store raw codes, tokens or verification keys, and deleting an account removes its challenge rows. Registration must not set confirmation flags merely because a challenge exists.

## Required implementation and release checks

The schema is not an enforcement mechanism by itself. Issuance locks the account row and replaces its previous channel challenge inside a transaction. Confirmation uses the same account-first lock order and locks the current challenge row; the service must enforce cooldown, expiry, attempt limits and single use; rotate the ID when resending; and check the current contact and security stamp before changing confirmation flags. A verification secret must be bound to the account, channel, exact destination, challenge ID and purpose. Use the existing Identity token infrastructure where suitable, and verify the configured token provider and lifetime behavior before enabling delivery. Resending rotates the challenge ID and token purpose, so the previous challenge ID cannot be consumed. Confirmation and challenge consumption are atomic.

Persistent account- and destination-based abuse limits across resends are implemented. Public routes still require IP-based limits and anti-enumeration protections. The five-attempt limit applies to a single challenge, not an unlimited series of challenges. Store no verification secrets in logs, URLs recorded by the server, or API responses. Database-level verified-contact uniqueness is implemented; account recovery, safe registration and prevention of unverified-contact squatting remain separate work before public self-registration, phone sign-in or invitation acceptance. No contact changes or password recovery are authorized by these current-contact challenges.


## Internal issuance service

The service validates the current unconfirmed account contact, enforces the persisted 60-second cooldown per channel and creates a fresh challenge ID. It uses Identity token providers (data-protected email token or phone code) with a purpose containing the channel, unique challenge ID and a digest of the destination. Delivery receives the challenge ID and secret only after the transaction commits. Results contain status, ID and expiry but never the secret. Failed delivery retains the cooldown; superseded challenge IDs remain invalid. A provider must not log destinations, tokens, or sensitive exception details.

Tests use the existing isolated PostgreSQL test database and an in-memory delivery fake. The real provider and authorized endpoints remain implementation and production release gates.


## Internal confirmation service

Confirmation looks up the challenge by both the account and challenge IDs, rejects revoked, consumed, expired, superseded or exhausted challenges, verifies the exact current contact, and checks the submitted secret through the configured Identity provider. Malformed or incorrect secret attempts increment the persisted count; the fifth failure exhausts the challenge and even a correct later secret cannot consume it. Successful confirmation uses the scoped Identity store and the same transaction to update only the matching contact's confirmation flag and consume the challenge. The security stamp is not rotated merely for confirmation so a separately issued challenge for the other channel can still be used.

A transaction-scoped PostgreSQL advisory lock serializes claims of the same channel and destination within this service. The service checks competing verified contacts only after successful secret validation. Partial unique indexes now enforce uniqueness for confirmed normalized email addresses and canonical phone numbers even if a writer bypasses this service. Safe account registration/contact-change flows and public-route abuse protection are still required before any public verification or invitation-acceptance API is enabled. A scoped service operation must use the same DbContext for Identity and challenge changes. No delivery provider or public endpoint is registered.


## Verified-contact safeguards

The migration adds unique partial indexes for verified normalized emails and verified phone numbers, retaining Identity's existing email lookup index. Confirmed values must be present; confirmed phones must match the canonical E.164 shape. The service still enforces Identity normalization and contact validity. Unverified records do not reserve a database verified-contact claim; Identity's current unique-email application policy remains unchanged until registration is redesigned. Existing inconsistent verified records or duplicate confirmed contacts will cause the migration to fail; no data is silently rewritten or deleted.

### Persistent budgets

Per channel, each account and each canonical destination independently receives five issuances and ten failed confirmations per fixed UTC calendar hour. The 60-second resend cooldown and five-attempt challenge limit still apply. Both budgets must permit an issuance or confirmation. A successful confirmation does not reset accumulated failures; issuing a new challenge does not reset budgets. A failed delivery consumes an issuance. Fixed windows can permit bursts around an hour boundary; additional public endpoint/IP abuse controls and denial-of-service protections are required before real delivery.

Account rows and transaction-scoped destination advisory locks serialize updates. The budget table contains account GUIDs and SHA-256 destination lookup digests, not raw destination strings. The latter are private pseudonymous data, not anonymous or suitable for logging. Expired rate rows must be pruned and account deletion/retention cleanup implemented before production; destination limits intentionally persist across accounts and challenge rotation.

### Verification audit events

Challenge issuance, each counted failed confirmation and successful confirmation are recorded transactionally with account ID, challenge ID, channel, event kind and UTC timestamp. No contact values, verification secrets, provider errors or IP addresses are stored in these events. Issuance records describe creation, not guaranteed delivery. Rate-limited and invalid-challenge requests do not generate unbounded audit rows. Audit rows cascade with account deletion; production retention and broader audit coverage remain separate release gates.
