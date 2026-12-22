# Invitation-only account registration

## Approved flow

1. Recipient opens an unexpired household invitation. Existing users sign in and accept it separately.
2. A new user supplies a display name, email and canonical phone number. Both contacts are required. The supplied contact or contacts targeted by the invitation must match.
3. Create a temporary, passwordless Identity account and a pending registration only after rechecking invitation validity and issuer authorization.
4. Prove control of both current contacts through independently delivered verification challenges, bound to the same pending registration session.
5. After both proofs, choose a password. Finalize the account and invalidate the registration capability atomically, then allow normal sign-in.
6. Accept the invitation in a separate authenticated transaction. Registration alone grants no household membership.

## Database and sign-in foundation

Existing users remain active by default. Identity must check account lifecycle in addition to its existing confirmed-email requirement. A pending account cannot store a password hash and must have an email, its normalized value and canonical phone number. Pending registration rows link one user and one invitation, have a unique digest of a registration capability and expire after 24 hours. Completion or cancellation clears the capability digest. Completion must occur before expiry. Removing a pending account cascades to its registration; physical invitation removal requires its registration record to be removed first.

The database does not establish ownership or enforce cross-table completion conditions. The enrollment service must set pending state and create the registration in one transaction, and atomically clear pending state, set a validated password and consume the registration capability only after both contacts are confirmed.

## Required before exposing enrollment endpoints

- Generate a random 32-byte browser capability and store only its SHA-256 digest. Keep the capability distinct from login cookies and invitation/contact tokens. Bind verification and password creation to the originating enrollment session; clicking a forwarded email link alone must not finalize an account.
- Recheck the invitation's current issuer permissions, household, expiry, revocation and consumption during start and finalization. A 24-hour registration never extends the invitation's lifetime.
- Serialize account/registration creation and cleanup; prevent an expired unfinished account from permanently reserving an email. Existing active accounts require sign-in, not password replacement. Expired or cancelled pending users and their verification data must be safely cleaned up before enabling new registration. Identity currently requires unique email through its user validator; do not silently overwrite existing accounts.
- Use generic public failure messages, rate limits, CSRF protections, secure cookies, no-store responses and independent contact delivery. The pending capability grants only enrollment operations, not household or application access.
- Require both verified contacts even when an invitation specifies only one. Existing development accounts are grandfathered; existing authentication rules remain.
- Prevent pending users from being granted ordinary sessions or memberships by any future auth or recovery flow.

## Registration start service

The backend-only `InvitationRegistrationService.BeginAsync` validates both contacts and the exact invitation token, locks and rechecks the issuer's active owner/administrator membership and the invitation, and creates the passwordless pending account and registration in one transaction. The capability is independently generated, its digest alone is saved, and its returned expiration is capped by the invitation. An existing account or registration is not overwritten, and no membership, sign-in session or verification message is created. Unavailable invitations, mismatched recipients and existing accounts share one failure status.

Abandoned pending accounts reserve their email and invitation until the maintenance cleanup operation runs. Actual delivery, scheduled cleanup, deployment security and browser enrollment must be completed before enabling public registration.


## Registration session validation

`InvitationRegistrationService.ValidateAsync` requires both the registration ID and the exact capability secret. It returns a backend-only snapshot of verification progress and the effective expiration, or null for all unavailable sessions. It never extends the lifetime, confirms contacts, signs in, or grants membership. The capability is intentionally reusable during enrollment; cancelled or completed records have their digest cleared and cannot be reused.

The transaction-aware validator rechecks all mutable authorization and expiry conditions after locking the issuer, household/membership, invitation, pending user and registration in that order. A status snapshot is not permission to perform a later mutation: verification, cleanup and finalization must use the same lock ordering and hold the transaction through any authorized writes. Enrollment routes are disabled by default.


## Enrollment-bound contact verification

`ContactVerificationService.IssueForRegistrationAsync` and `ConfirmForRegistrationAsync` accept the registration ID and capability separately from a verification challenge ID and secret. They derive the pending user exclusively from locked registration validation inside the existing contact-verification transaction. Ordinary account verification rejects pending users. Enrollment tokens have a separate Identity token purpose containing the registration ID, challenge ID, channel and destination digest. All existing cooldown, attempt, rate-limit, uniqueness and audit protections remain active. No additional challenge schema is needed: each pending user has exactly one registration.

Each issuance and confirmation rechecks the effective enrollment deadline after waiting for contact locks. Stored challenge durations retain their schema-defined lifetimes; returned enrollment challenge expiration is capped by the session, and no confirmation may proceed with an expired or invalidated session. External delivery still happens only after the issuance transaction commits. A revocation after commit cannot retract an already-issued message, but the challenge cannot subsequently be confirmed through the invalid session. Confirming both channels does not activate the account or accept the invitation.


## Abandoned registration cleanup

`RegistrationCleanupService` is a backend-only maintenance operation. It can discover eligible rows in bounded batches of at most 100, and rechecks each under the same lock ordering as registration and verification before deletion. Only unfinished, passwordless pending accounts with an expired registration, expired invitation, revoked invitation or cancelled registration are eligible. It refuses inconsistent accounts with household memberships, invitation references, roles, external logins or claims. Active or completed accounts are preserved. A temporarily inaccessible household or issuer does not by itself trigger deletion.

Deletion removes the temporary account, its registration and associated verification records through existing foreign-key cascades. The invitation and household remain intact, and both rate-limit scopes are retained (the destination budget must not be reset by starting over). A still-valid invitation can be used to start again after cleanup. The operation is not scheduled or exposed over HTTP yet; a future trusted maintenance job must invoke it, and a separate retention policy must handle old rate-limit records. No production data is removed by this increment itself.


## Account activation

`InvitationRegistrationService.ActivateAsync` checks the registration capability using the same locked validation as verification, requires both verified contacts, and enforces the configured Identity password validators and the login endpoint's 128-character input bound. The password is passed to Identity's password-add operation, not stored or logged as plaintext. Clearing the pending flag, setting the password hash and rotating the security stamp, completing the registration, clearing its capability digest and revoking any unused verification challenges occur in one database transaction. A failed Identity update or elapsed enrollment deadline rolls back the transaction; a consumed capability cannot set a second password.

The resulting account can sign in normally, but activation does not accept an invitation, create a household membership or issue a login cookie. Completed registration records remain for lifecycle tracking and cannot be purged by abandoned-account cleanup. Enrollment HTTP endpoints are gated by configuration and actual contact delivery remains unconfigured.


## Joining the household

After activation, the recipient signs in normally and supplies the original invitation capability to the separate invitation acceptance service. The registration capability cannot be reused as an invitation. Acceptance grants only the Member role, requires current verified target matching, and preserves the completed registration record. Activation uses the gated registration API. Invitation acceptance uses a separate authenticated endpoint.


## Registration HTTP API

Registration is disabled by default (`Registration:Enabled = false`). Even if enabled, requests fail closed with 503 unless an `IContactVerificationDelivery` implementation is registered. No real provider or scheduled maintenance job is configured in this increment; do not enable registration for deployment until both exist, HTTPS and reverse-proxy settings are validated, and the full flow is tested. The fake provider is only registered in integration tests.

Use `GET /api/auth/csrf` and send the X-XSRF-TOKEN request header on every POST. All enrollment calls are anonymous-account operations; signed-in users must sign out first. A successful start stores the registration ID and capability together in an HttpOnly, SameSite=Strict cookie with the effective registration expiration. HTTPS uses Secure cookies (production always uses a Secure `__Host-` cookie). This is not an authentication cookie and is never returned in a response body.

| Method and path | Request / response |
|---|---|
| POST /api/registration/start | invitationToken, displayName, email, phoneNumber; 201 and verification status |
| GET /api/registration/session | Cookie only; emailConfirmed, phoneConfirmed, expiresAtUtc |
| POST /api/registration/verification/issue | channel: Email or Phone; challengeId and expiresAtUtc |
| POST /api/registration/verification/confirm | challengeId, code; 204 on success |
| POST /api/registration/activate | password; 204, clears enrollment cookie; normal sign-in remains separate |
| POST /api/household-invitations/accept | Authenticated request, token in body; household summary after success |

Enrollment and acceptance responses use no-store, including early failures. Enrollment is limited to 20 requests/minute per observed IP, without a queue; persistent verification account/destination budgets remain in place. Acceptance shares the invitation-management IP limit. Request bodies on these routes are bounded to 8 KiB (including an enforced server body-size limit when the hosting feature is available). Enrollment and acceptance DTOs containing credentials or contacts redact their string representations. No invitation, registration or challenge secret is returned in response JSON or placed in request URLs. The registration cookie's path is required to be / for the production __Host- prefix; it is only interpreted by registration routes. Do not enable request-body or cookie logging at the app or proxy.

## Recipient registration interface

On the invitation page, signed-out recipients can select **Create an account**. The form requires a display name, email address, and international-format phone number. It starts enrollment only after an explicit submission. The interface first checks for an existing registration using the HttpOnly cookie, and can resume verified-contact progress after a refresh via **Resume registration** on /invite. The original invitation link or code is still required to join after activation. Do not persist it to browser storage.

Each verification challenge is requested explicitly. The challenge ID and entered code are kept only in component memory, so resuming after a refresh requires requesting a new challenge for any unverified contact, subject to server cooldowns. The server controls verification state; after confirmation, the client reloads the enrollment status before showing password entry. Password and confirmation are cleared after submission. Activation creates the account but does not sign in or join a household: the recipient returns to the existing sign-in and acceptance controls.

The interface handles disabled registration (503), invalid or expired enrollment, conflicting state, and rate limits without exposing raw server errors. Registration remains disabled by default. Automated integration tests use fictional contacts and fake delivery only. A deployed provider and cleanup scheduling are prerequisites for production enrollment.


## Local development delivery (Mailpit)

For manual enrollment testing, run Mailpit natively on the development computer.
Bind its SMTP server to 127.0.0.1:1025 and web inbox to 127.0.0.1:8025.
Do not enable SMTP forwarding or relaying, expose the inbox, or expose the
development API through a tunnel, reverse proxy, or LAN binding.

Both configuration flags default to false. Use process-local environment variables
`Registration__Enabled=true` and `Registration__DevelopmentMailpitEnabled=true`
with ASP.NET Core's Development environment. Enabling the Mailpit flag outside
Development fails startup. Enrollment additionally rejects non-loopback requests
when this provider is registered.

Use fictional contacts only: emails at example.test and phones from
+12025550100 through +12025550199. The development registration start endpoint
rejects other contacts before creating a pending account. Email verification
arrives in Mailpit at the supplied fictional email address. SMS verification
arrives as an email to sms-<digits>@example.test. Enter the original verification
code from the message body into the application. The provider uses the same
challenge issuance, confirmation, expiration, rate limits, audit and activation
services as the normal enrollment flow; it never auto-confirms either channel.

The SMTP connection is deliberately fixed to local loopback, with no credentials
or TLS for this local-only transport. A missing Mailpit process fails delivery
rather than verifying the contact. Use a dedicated development database, clear
test messages when finished, and unset both flags before running normally.
Abandoned enrollments still need the existing maintenance operation; do not
reuse the same reserved addresses for unrelated test registrations.

No production email/SMS delivery, automatic cleanup, or production readiness
is provided by this development adapter. Never use real personal contacts in
this mode or transfer the development database or inbox to production.
