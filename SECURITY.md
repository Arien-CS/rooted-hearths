# Security policy

Development-stage project; not yet ready for production or real personal data.

## Baseline
Use secure framework authentication, MFA and recovery; protect sessions, CSRF, rate limits and input. Deny by default for records, files, notifications and realtime subscriptions. Test cross-household, cross-user, anonymous, revoked membership and direct-object access. Protect API/OAuth tokens, calendar URLs and keys; no secrets in Git or logs. Validate image uploads, limits and file serving. Guard feed retrieval against SSRF: restrict destinations, revalidate DNS/redirects, bound sizes and timeouts. Use safe parsing and reject unsafe media.

Audit important actions without sensitive payloads. Protect backup keys separately; encrypted off-device backups and validated restores. Soft deletion has explicit retention and privacy rules; document backup retention. Prevent caching of authenticated data by proxies and service workers. Avoid sending private data to external AI without authorization. Future location sharing must be opt-in, revocable and transparent.

Report suspected vulnerabilities privately to the project owner; a public reporting channel must be chosen before public release. Never disclose live personal data or credentials in issues.

## Release gates
Security tests and dependency/secret checks pass; authorized cross-device access verified; migration and restore tested; deployment reviewed manually; no production secrets/private data in repository. Do not claim these have passed until verified.
