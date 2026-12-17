# Roadmap

The following are planned, not implemented. Complete security and verification alongside features rather than postponing them until release.

## v1.0 — core platform (initial usable release)
### 0. Project governance
- [ ] Review AGENTS.md and AI-USAGE.md
- [ ] Create public repository, approve license, milestones and issues; owner controls commits
### 1. Foundation
- [ ] Angular frontend and ASP.NET Core backend; modular monolith
- [ ] PostgreSQL, EF Core migrations, Docker Compose, CI and test infrastructure
- [ ] Establish secrets policy, threat model and development/production separation
### 2. Accounts and households
- [ ] Invite-only registration, secure sessions, password hashing, MFA and recovery
- [ ] Household creation, invitations, membership, roles and switching
- [ ] Personal and shared records; authorization, rate limiting and audit logs
### 3. Shared infrastructure
- [ ] SignalR collaboration, edit concurrency handling and reconnect recovery
- [ ] Device time zone display; preserve recurrence time zones and all-day dates
- [ ] Soft deletion, restore, permanent deletion and configurable retention
- [ ] Import/export infrastructure; notification and future authorized AI action interfaces
### 4. Layout foundations
- [ ] Module/widget registry, responsive grid, versioned layout preferences and theme tokens
- [ ] Independent user arrangements, defaults, reset and migration paths
### 5. Everyday features
- [ ] Calendar: daily/weekly/monthly grid and agenda, create/edit/delete/restore, recurrence, personal/shared events, source colors, ICS import/export
- [ ] Grocery lists: multiple personal/shared lists, items, quantities, completion and restoration
- [ ] Tasks: assignment, due dates, recurrence, completion, restoration
- [ ] Dashboard: upcoming schedule, shifts, groceries, tasks and quick-add
### 6. Personalization
- [ ] Photo headers on major pages; private photo uploads, library, thumbnails, storage quotas, soft delete
- [ ] Rotating photos, gentle fade, adjustable height/blur/overlay, on/off and individual preferences
- [ ] Preset/custom colors, light/dark/system themes, accessible contrast and reduced motion
- [ ] Bottom navigation, long-press rearrangement, pin/unpin, always-accessible All Features and search
- [ ] Desktop sidebar, responsive dashboard, layout reset
### 7. Integrations
- [ ] Outlook via Microsoft Graph, read-only first, OAuth delegated permissions and secure token storage
- [ ] Generic iCalendar subscriptions, including Sling personal shifts if employer plan supports it
- [ ] Configurable refresh and Sync Now; timestamp/status/errors, deduplication and change reconciliation
- [ ] Calendar visibility and sharing; disconnect, credentials protected, source identifiers
### 8. PWA and production
- [ ] Manifest, icons, safe offline fallback, no private API caching, cross-device testing
- [ ] Raspberry Pi 5 with SSD, 64-bit OS, container deployment and free HTTPS access via Tailscale Funnel (validate suitability)
- [ ] Private database/network, automated scanning and security tests
- [ ] Encrypted database backups and configurable encrypted photo backups; off-device restore test
- [ ] Monitor resources/storage; test data migrations and rollback/recovery
- [ ] Setup wizard, fictional demo, README/screenshots, installation/security/backup/upgrade documentation; release
## v1.1 — intelligence and convenience
AI assistant and permission enforcement, schedule screenshot extraction with review, availability finder, briefings, reminders/push notifications/quiet hours, two-way Outlook if authorized, resizable widgets, multiple dashboards and device-specific layouts, routines and optional shortcuts.
## v1.2 — household management
Recipes, meal planning and grocery generation, pantry/barcode support, notes, maintenance and inventory, deliveries, shared albums and memories. Photo frame: lightweight Pi slideshow in physical touchscreen display (display-only initially), PWA remote controls, timer/shuffle/overlays and optional touch dashboard later.
## v1.3 — finances and relationships
Expenses, budgets, savings, bills, wishlists, anniversaries, memories, date ideas, private gifts, love notes, prayers/devotionals and travel planning.
## v2.0 — complete interface customization
Visual editor, resizable/styled/configurable widgets, navigation styling, typography/spacing, templates, layout import/export/sharing, compatibility migrations, extension documentation.
## v3.0 — voluntary household location sharing (final planned major release)
OwnTracks-compatible integration, consent-based location sharing, map and freshness, temporary/pause/revoke controls, saved places, geofencing and notifications, optional trip history and retention, encryption/export/deletion and security/privacy assessment. No mandatory native Apple fees. Background updates depend on device settings and OS.
## Backlog
Optional home automation, encrypted document vault, emergency information, homestead management, livestock/garden/equipment/feed and 4-H planning. Pi-hole is out of scope.
