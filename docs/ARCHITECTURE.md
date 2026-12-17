# Architecture baseline (review before implementation)

A modular monolith, with shared Angular/TypeScript PWA, ASP.NET Core/C# backend, PostgreSQL and EF Core migrations. SignalR distributes authorized change notifications; clients re-fetch after reconnect and resolve conflicts. Use background jobs for external subscriptions and backups. Develop/test locally, deploy built images to ARM64 Raspberry Pi 5.

Modules: Identity, Households, Calendar, Grocery, Tasks, Dashboard, Media, Personalization, Integrations, Notifications, Audit, future AI and Location.

## Data boundaries
Users have memberships in one or more households. Personal records have explicit owners; shared records belong to a household. Every query and write uses authenticated ownership/membership checks, regardless of the active household shown by the client. Real-time groups are not trusted authorization boundaries. Membership revocation must invalidate access. Stored user layouts reference registered widget identifiers, never executable user code.

The household management module and active household selection are described in [Household management](HOUSEHOLD-MANAGEMENT.md). The browser preference is never an authorization decision.

Events store instants plus applicable time zone metadata; date-only events retain dates, not UTC midnight conversions. Recurrence follows the source's intended time zone. Clients display instants in their current device zone.

## Integrations
Read-only Outlook initially; delegated OAuth, least privilege, token protection. Sling via a personal ICS feed if the employer enables calendar synchronization. External feeds are untrusted, and URLs are secrets. Scheduler permits bounded configurable refresh and manual requests, using source-specific stable identifiers and reconciliation; do not treat a rolling feed window as proof of cancellation. External feeds may be delayed. Document employer/account restrictions.

## Deployment
Docker Compose, 64-bit Raspberry Pi OS on SSD. Tailscale Funnel is a candidate no-domain HTTPS entry point; validate capacity/availability and secure before exposing the app publicly. Private database port and records, runtime secrets outside repo, separate backup destination, restore tests. No mandatory paid services. Free-tier availability can change. Photo frame runs a lightweight read-only local slideshow client, PWA remote controls; touchscreen optional later.

## Decisions pending
- Exact supported framework versions and development prerequisites.
- Detailed identity/recovery and multi-household permission model.
- API design and first schema.
- Encryption key/recovery storage and backup format.
- Integration availability, load/volume expectations and Pi RAM.
- License, final logo, release readiness criteria.
