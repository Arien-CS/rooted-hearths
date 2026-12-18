# Contact verification challenges

This increment adds persistence only; existing registration, sign-in and contact confirmation behavior is unchanged. No verification endpoints, delivery providers or secrets are enabled.

## Approved verification settings

- Email: verification link, valid for 30 minutes.
- Phone: six-digit code, valid for five minutes.
- Five failed attempts per challenge; a 60-second minimum resend cooldown.
- Verification challenges are single-use and provider-neutral. Real delivery is separate from automated tests; no paid provider is required to develop the application.

## Stored state

Each account has at most one current challenge per channel, with a newly generated ID on issuance. The destination is the normalized email or canonical E.164 phone. The record stores creation and expiration, failed attempts and mutually exclusive consumption/revocation timestamps. The database constrains the channel, lifetime, attempt bounds and terminal timestamp consistency. These rows do not store raw codes, tokens or verification keys, and deleting an account removes its challenge rows. Registration must not set confirmation flags merely because a challenge exists.

## Required implementation and release checks

The schema is not an enforcement mechanism by itself. Future issuance and verification must lock the account and current challenge in the same order in a transaction; enforce cooldown, expiry, attempt limits and single use; rotate the ID when resending; and check the current contact and security stamp before changing confirmation flags. A verification secret must be bound to the account, channel, exact destination, challenge ID and purpose. Use the existing Identity token infrastructure where suitable, and verify the configured token provider and lifetime behavior before enabling delivery. Challenge state must not allow a code from an earlier resend to verify the new challenge. Confirm the contact and consume the challenge atomically.

Add account- and destination-based abuse limits across resends, plus IP-based limits, to stop repeated requests from resetting an effective guessing budget. The five-attempt limit applies to a single challenge, not an unlimited series of challenges. Store no verification secrets in logs, URLs recorded by the server, or API responses. Design verified-contact uniqueness and account recovery separately before enabling public self-registration, phone sign-in or invitation acceptance. No contact changes or password recovery are authorized by these current-contact challenges.
