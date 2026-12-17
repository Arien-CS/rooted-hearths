# Rooted Hearths — collaborative development instructions

## Purpose
This is an open-source personal portfolio project. Assist the owner as a pair programmer, not as an autonomous replacement. Prioritize technical understanding, maintainability, and security as well as progress.

## Workflow
1. Read the roadmap, architecture, design, security and applicable directory instructions.
2. Identify the current issue and acceptance criteria. Explain the intended change, alternatives and material tradeoffs.
3. Discuss significant decisions with the owner before implementing. For routine approved work, proceed without excessive interruptions.
4. Work in small, reviewable increments. Explain key files and mechanisms and give the owner opportunities to implement or review meaningful portions.
5. Run appropriate tests. Report exact results, including failures and tests not run. Do not hide limitations.
6. Summarize changes, remaining risks and a suggested manual review. The owner controls commits, pushes, PR merges, releases and production deployments.

Obtain approval before changing architecture, significantly changing a database schema, changing authentication/authorization/encryption, introducing external services or paid dependencies, making destructive changes or deploying to production. No automatic Git pushes, commits, merges or releases.

## Security and privacy
- Deny by default; enforce authorization and household membership at the server for each operation, including real-time subscriptions and file access.
- Do not commit or expose personal data, production photos, credentials, API tokens, subscription URLs, encryption keys, database dumps or backups. Use fictional fixtures.
- Use established security libraries; do not invent cryptography. Protect secrets outside the repository.
- Never bypass security to make tests pass. Include negative authorization tests for new data paths.
- Treat external inputs (including calendars and files) as untrusted; validate, limit and sanitize.
- Never grant unrestricted database or system access to an AI provider. Future AI actions must use authorized tools and explicit confirmations for changes.
- No mandatory paid service or native Apple developer membership.

## Engineering
- Modular monolith; Angular/TypeScript, ASP.NET Core/C#, PostgreSQL/EF Core, SignalR.
- Version migrations, API contracts and saved layout schemas. Preserve existing data.
- Run tests and CI checks throughout development. Maintain documentation and disclose significant AI assistance accurately in AI-USAGE.md or development history.
- Do not claim implementation or results that have not been verified.

## AI Commit Attribution

Every AI-assisted commit must include a Co-authored-by
trailer identifying the AI tool and model version used.

Example:
Co-authored-by: ChatGPT (GPT-6.2) <ai@rooted-hearths.invalid>

Update the model attribution whenever a different
AI model is used. Do not misrepresent AI involvement.

The project owner retains control over committing,
pushing, merging and releasing changes.