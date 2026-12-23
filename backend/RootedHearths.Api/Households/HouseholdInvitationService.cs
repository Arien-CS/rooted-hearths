using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using RootedHearths.Api.Data;
using RootedHearths.Api.Identity;

namespace RootedHearths.Api.Households;

public class HouseholdInvitationService(
    RootedHearthsDbContext database,
    ILookupNormalizer normalizer)
{
    public const int DefaultLifetimeHours = 48;
    private const int TokenSizeBytes = 32;

    public async Task<(InvitationOperationStatus Status, IReadOnlyList<HouseholdInvitationSummary>? Invitations)>
        ListAsync(Guid userId, Guid householdId,
            CancellationToken cancellationToken = default)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, cancellationToken);

        var authorization = await LockManagerMembershipAsync(
            userId, householdId, cancellationToken);

        if (authorization != InvitationOperationStatus.Success)
        {
            return (authorization, null);
        }

        var now = DateTimeOffset.UtcNow;

        // Project only the public summary fields; token hashes are not read.
        var summaries = await database.HouseholdInvitations
            .AsNoTracking()
            .Where(invitation => invitation.HouseholdId == householdId)
            .OrderByDescending(invitation => invitation.CreatedAtUtc)
            .ThenBy(invitation => invitation.Id)
            .Select(invitation => new HouseholdInvitationSummary(
                invitation.Id,
                invitation.NormalizedEmail,
                invitation.PhoneNumber,
                invitation.CreatedAtUtc,
                invitation.ExpiresAtUtc,
                invitation.AcceptedAtUtc != null ? "Accepted"
                    : invitation.RevokedAtUtc != null ? "Revoked"
                    : invitation.ExpiresAtUtc <= now ? "Expired" : "Pending",
                invitation.ReinstatementRemovalEventId != null))
            .ToListAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return (InvitationOperationStatus.Success, summaries);
    }

    public async Task<(InvitationOperationStatus Status, InvitationCreatedResponse? Created)>
        CreateAsync(Guid userId, Guid householdId, string? email, string? phoneNumber,
            int? lifetimeHours, CancellationToken cancellationToken = default)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, cancellationToken);

        var authorization = await LockManagerMembershipAsync(
            userId, householdId, cancellationToken);

        if (authorization != InvitationOperationStatus.Success)
        {
            return (authorization, null);
        }

        var lifetime = lifetimeHours ?? DefaultLifetimeHours;

        if (lifetime is < 1 or > 168
            || (email is null && phoneNumber is null)
            || !ContactVerificationPolicy.TryNormalizeEmail(email, normalizer, out var normalizedEmail)
            || !ContactVerificationPolicy.IsCanonicalPhone(phoneNumber))
        {
            return (InvitationOperationStatus.InvalidInput, null);
        }

        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(TokenSizeBytes));

        // Align precision with PostgreSQL so the issued dates match subsequent reads.
        var now = DateTimeOffset.UtcNow;
        now = now.AddTicks(-(now.Ticks % 10));

        var invitation = new HouseholdInvitation
        {
            HouseholdId = householdId,
            CreatedByUserId = userId,
            NormalizedEmail = normalizedEmail,
            PhoneNumber = phoneNumber,
            TokenHash = HashToken(token),
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddHours(lifetime)
        };

        database.HouseholdInvitations.Add(invitation);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return (InvitationOperationStatus.Success,
            new InvitationCreatedResponse(Summarize(invitation, now), token));
    }

    public async Task<(InvitationOperationStatus Status, IReadOnlyList<FormerHouseholdMemberSummary>? Members)>
        ListFormerMembersAsync(Guid userId, Guid householdId,
            CancellationToken cancellationToken = default)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        var authorization = await LockManagerMembershipAsync(userId, householdId, cancellationToken);
        if (authorization != InvitationOperationStatus.Success)
            return (authorization, null);

        var actorRole = await database.HouseholdMemberships.Where(item =>
            item.HouseholdId == householdId && item.UserId == userId)
            .Select(item => item.Role).SingleAsync(cancellationToken);

        // Do not expose verified contact data; managers must supply a known
        // contact when explicitly inviting a former member.
        var members = await database.HouseholdMemberships.AsNoTracking()
            .Where(item => item.HouseholdId == householdId
                && item.Status == MembershipStatus.Revoked && !item.User.IsRegistrationPending
                && (actorRole == HouseholdRole.Owner || item.Role == HouseholdRole.Member)
                && database.HouseholdMemberRemovalEvents.Any(removal =>
                    removal.HouseholdId == householdId && removal.TargetUserId == item.UserId
                    && !database.HouseholdInvitations.Any(invitation =>
                        invitation.ReinstatementRemovalEventId == removal.Id
                        && invitation.AcceptedAtUtc != null)))
            .OrderBy(item => item.User.DisplayName).ThenBy(item => item.UserId)
            .Select(item => new { item.UserId, item.User.DisplayName, item.Role })
            .ToListAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (InvitationOperationStatus.Success, members.Select(item =>
            new FormerHouseholdMemberSummary(item.UserId, item.DisplayName, item.Role.ToString())).ToList());
    }

    public async Task<(InvitationOperationStatus Status, InvitationCreatedResponse? Created)>
        CreateReinstatementAsync(Guid userId, Guid householdId, Guid targetId,
            string? email, string? phoneNumber, int? lifetimeHours,
            CancellationToken cancellationToken = default)
    {
        var lifetime = lifetimeHours ?? DefaultLifetimeHours;
        if (userId == Guid.Empty || targetId == Guid.Empty || householdId == Guid.Empty
            || userId == targetId || lifetime is < 1 or > 168
            || (email is null && phoneNumber is null)
            || !ContactVerificationPolicy.TryNormalizeEmail(email, normalizer, out var normalizedEmail)
            || !ContactVerificationPolicy.IsCanonicalPhone(phoneNumber))
            return (InvitationOperationStatus.InvalidInput, null);

        // Avoid locking unrelated accounts for an unauthorized caller.
        var actor = await database.HouseholdMemberships.AsNoTracking().SingleOrDefaultAsync(item =>
            item.HouseholdId == householdId && item.UserId == userId
            && item.Status == MembershipStatus.Active && item.Household.DeletedAtUtc == null,
            cancellationToken);
        if (actor is null)
            return (InvitationOperationStatus.NotFound, null);
        if (actor.Role is not (HouseholdRole.Owner or HouseholdRole.Administrator))
            return (InvitationOperationStatus.Forbidden, null);
        if (!await database.HouseholdMemberships.AnyAsync(item => item.HouseholdId == householdId
            && item.UserId == targetId && item.Status == MembershipStatus.Revoked, cancellationToken))
            return (InvitationOperationStatus.NotFound, null);

        await using var transaction = await database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        var accounts = await database.Users.FromSqlInterpolated(
            $"""
            SELECT u.* FROM "AspNetUsers" AS u
            WHERE u."Id" = {userId} OR u."Id" = {targetId}
            ORDER BY u."Id"
            FOR UPDATE OF u
            """).AsNoTracking().ToListAsync(cancellationToken);
        var target = accounts.SingleOrDefault(item => item.Id == targetId);
        if (accounts.Count != 2 || accounts.Any(item => item.IsRegistrationPending)
            || target is null || string.IsNullOrWhiteSpace(target.PasswordHash) || !target.EmailConfirmed)
            return (InvitationOperationStatus.NotFound, null);

        var authorization = await LockManagerMembershipAsync(userId, householdId, cancellationToken);
        if (authorization != InvitationOperationStatus.Success)
            return (authorization, null);

        var currentActorRole = await database.HouseholdMemberships.Where(item =>
            item.HouseholdId == householdId && item.UserId == userId)
            .Select(item => item.Role).SingleAsync(cancellationToken);
        var former = await database.HouseholdMemberships.AsNoTracking().SingleOrDefaultAsync(item =>
            item.HouseholdId == householdId && item.UserId == targetId
            && item.Status == MembershipStatus.Revoked, cancellationToken);
        if (former is null)
            return (InvitationOperationStatus.NotFound, null);
        if (currentActorRole == HouseholdRole.Administrator && former.Role != HouseholdRole.Member)
            return (InvitationOperationStatus.Forbidden, null);

        var removalId = await FindUnconsumedRemovalAsync(householdId, targetId, cancellationToken);
        if (removalId is null || !ContactVerificationPolicy.MatchesVerifiedRecipient(
                target, normalizedEmail, phoneNumber, normalizer))
            return (InvitationOperationStatus.InvalidInput, null);

        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(TokenSizeBytes));
        var now = DateTimeOffset.UtcNow;
        now = now.AddTicks(-(now.Ticks % 10));
        var invitation = new HouseholdInvitation
        {
            HouseholdId = householdId,
            CreatedByUserId = userId,
            ReinstatementRemovalEventId = removalId,
            NormalizedEmail = normalizedEmail,
            PhoneNumber = phoneNumber,
            TokenHash = HashToken(token),
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddHours(lifetime)
        };
        database.HouseholdInvitations.Add(invitation);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (InvitationOperationStatus.Success,
            new InvitationCreatedResponse(Summarize(invitation, now), token));
    }

    private async Task<Guid?> FindUnconsumedRemovalAsync(Guid householdId, Guid targetId,
        CancellationToken cancellationToken)
    {
        var latest = await database.HouseholdMemberRemovalEvents.AsNoTracking()
            .Where(item => item.HouseholdId == householdId && item.TargetUserId == targetId)
            .OrderByDescending(item => item.OccurredAtUtc).ThenByDescending(item => item.Id)
            .Select(item => (Guid?)item.Id).FirstOrDefaultAsync(cancellationToken);
        if (latest is null || await database.HouseholdInvitations.AnyAsync(invitation =>
            invitation.ReinstatementRemovalEventId == latest && invitation.AcceptedAtUtc != null,
            cancellationToken))
            return null;
        return latest;
    }

    public async Task<InvitationOperationStatus> RevokeAsync(Guid userId,
        Guid householdId, Guid invitationId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, cancellationToken);

        var authorization = await LockManagerMembershipAsync(
            userId, householdId, cancellationToken);

        if (authorization != InvitationOperationStatus.Success)
        {
            return authorization;
        }

        // Lock only an invitation belonging to the already-authorized household.
        // Materialize directly, without composing a subquery around FOR UPDATE.
        var invitations = await database.HouseholdInvitations.FromSqlInterpolated(
            $"""
            SELECT i.*
            FROM household_invitations AS i
            WHERE i.id = {invitationId}
                AND i.household_id = {householdId}
            FOR UPDATE OF i
            """).ToListAsync(cancellationToken);

        var invitation = invitations.SingleOrDefault();

        if (invitation is null)
        {
            return InvitationOperationStatus.NotFound;
        }

        var now = DateTimeOffset.UtcNow;

        if (invitation.AcceptedAtUtc != null || invitation.RevokedAtUtc != null
            || invitation.ExpiresAtUtc <= now || now < invitation.CreatedAtUtc)
        {
            return InvitationOperationStatus.Conflict;
        }

        invitation.RevokedAtUtc = now;
        invitation.RevokedByUserId = userId;

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return InvitationOperationStatus.Success;
    }

    /// <summary>
    /// Accepts an invitation for an already-authenticated, active recipient.
    /// The caller must derive recipientUserId from the authenticated principal,
    /// never from request data. There is no public endpoint in this increment.
    /// </summary>
    public async Task<InvitationAcceptanceResult> AcceptAsync(
        Guid recipientUserId, string? token, CancellationToken cancellationToken = default)
    {
        if (recipientUserId == Guid.Empty || token is not { Length: 43 }
            || token.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '-' or '_')))
        {
            return new(InvitationAcceptanceStatus.Unavailable);
        }

        var digest = HashToken(token);
        await using var transaction = await database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.ReadCommitted, cancellationToken);

        // Pending recipients cannot authenticate. Reject them before taking
        // the two-active-user lock sequence, then repeat the check under lock.
        if (!await database.Users.AnyAsync(item => item.Id == recipientUserId
            && !item.IsRegistrationPending && item.PasswordHash != null && item.EmailConfirmed,
            cancellationToken))
        {
            return new(InvitationAcceptanceStatus.Unavailable);
        }

        var candidate = await database.HouseholdInvitations.AsNoTracking()
            .Where(item => item.TokenHash == digest)
            .Select(item => new { item.Id, item.HouseholdId, item.CreatedByUserId })
            .SingleOrDefaultAsync(cancellationToken);
        if (candidate is null)
        {
            return new(InvitationAcceptanceStatus.Unavailable);
        }

        // Lock both active accounts in database UUID order before household
        // locks. This serializes acceptances and existing account/household
        // mutations, including simultaneous cross-invitations.
        var accounts = await database.Users.FromSqlInterpolated(
            $"""
            SELECT u.* FROM "AspNetUsers" AS u
            WHERE u."Id" = {recipientUserId} OR u."Id" = {candidate.CreatedByUserId}
            ORDER BY u."Id"
            FOR UPDATE OF u
            """).AsNoTracking().ToListAsync(cancellationToken);
        var recipient = accounts.SingleOrDefault(item => item.Id == recipientUserId);
        var issuer = accounts.SingleOrDefault(item => item.Id == candidate.CreatedByUserId);
        if (recipient is null || recipient.IsRegistrationPending
            || string.IsNullOrWhiteSpace(recipient.PasswordHash) || !recipient.EmailConfirmed
            || issuer is null || issuer.IsRegistrationPending)
        {
            return new(InvitationAcceptanceStatus.Unavailable);
        }

        var authorization = await LockManagerMembershipAsync(
            candidate.CreatedByUserId, candidate.HouseholdId, cancellationToken);
        if (authorization != InvitationOperationStatus.Success)
        {
            return new(InvitationAcceptanceStatus.Unavailable);
        }

        var invitations = await database.HouseholdInvitations.FromSqlInterpolated(
            $"""
            SELECT i.* FROM household_invitations AS i
            WHERE i.id = {candidate.Id} AND i.household_id = {candidate.HouseholdId}
                AND i.created_by_user_id = {candidate.CreatedByUserId}
                AND i.token_hash = {digest}
            FOR UPDATE OF i
            """).AsNoTracking().ToListAsync(cancellationToken);

        var invitation = invitations.SingleOrDefault();
        var now = DateTimeOffset.UtcNow;
        if (invitation is null || now < invitation.CreatedAtUtc || now >= invitation.ExpiresAtUtc
            || invitation.AcceptedAtUtc is not null || invitation.RevokedAtUtc is not null
            || !ContactVerificationPolicy.MatchesVerifiedRecipient(recipient,
                invitation.NormalizedEmail, invitation.PhoneNumber, normalizer))
        {
            return new(InvitationAcceptanceStatus.Unavailable);
        }

        var existing = await database.HouseholdMemberships.SingleOrDefaultAsync(item =>
            item.HouseholdId == invitation.HouseholdId && item.UserId == recipientUserId,
            cancellationToken);
        if (invitation.ReinstatementRemovalEventId is Guid removalId)
        {
            // Closed over the shared household lock: verify this exact removal
            // belongs to the recipient and has not already been reversed.
            if (existing is null || existing.Status != MembershipStatus.Revoked
                || await FindUnconsumedRemovalAsync(invitation.HouseholdId, recipientUserId,
                    cancellationToken) != removalId)
                return new(InvitationAcceptanceStatus.Unavailable);

            var issuerRole = await database.HouseholdMemberships.Where(item =>
                item.HouseholdId == invitation.HouseholdId && item.UserId == issuer.Id)
                .Select(item => item.Role).SingleAsync(cancellationToken);
            if (issuerRole == HouseholdRole.Administrator && existing.Role != HouseholdRole.Member)
                return new(InvitationAcceptanceStatus.Unavailable);
        }
        else if (existing is not null)
        {
            // Standard invitations never overwrite or reactivate a membership.
            return new(InvitationAcceptanceStatus.MembershipExists);
        }

        var householdName = await database.Households.AsNoTracking()
            .Where(item => item.Id == invitation.HouseholdId && item.DeletedAtUtc == null)
            .Select(item => item.Name).SingleOrDefaultAsync(cancellationToken);
        if (householdName is null)
        {
            return new(InvitationAcceptanceStatus.Unavailable);
        }

        // Follow HouseholdService's exact, case-insensitive duplicate-name rule.
        var pattern = householdName.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        if (await database.HouseholdMemberships.AnyAsync(item =>
            item.UserId == recipientUserId && item.Status == MembershipStatus.Active
            && item.Household.DeletedAtUtc == null
            && EF.Functions.ILike(item.Household.Name, pattern, "\\"), cancellationToken))
        {
            return new(InvitationAcceptanceStatus.DuplicateName);
        }

        now = DateTimeOffset.UtcNow;
        now = now.AddTicks(-(now.Ticks % 10));
        if (now < invitation.CreatedAtUtc || now >= invitation.ExpiresAtUtc)
        {
            return new(InvitationAcceptanceStatus.Unavailable);
        }

        // Both the invitation and membership are changed in one transaction.
        // No data is returned for an unverified or otherwise unavailable invite.
        var consumed = await database.HouseholdInvitations.Where(item =>
            item.Id == invitation.Id && item.TokenHash == digest
            && item.AcceptedAtUtc == null && item.RevokedAtUtc == null
            && item.CreatedAtUtc <= now && item.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.AcceptedAtUtc, (DateTimeOffset?)now)
                .SetProperty(item => item.AcceptedByUserId, (Guid?)recipientUserId),
                cancellationToken);
        if (consumed != 1)
        {
            return new(InvitationAcceptanceStatus.Unavailable);
        }

        if (existing is not null)
        {
            // Preserve original join date and membership identity. Privileged
            // access must be granted again explicitly by an owner.
            existing.Status = MembershipStatus.Active;
            existing.Role = HouseholdRole.Member;

            // Invalidate competing invitations tied to the same removal event.
            // The consumed invitation itself is the durable reinstatement audit.
            await database.HouseholdInvitations.Where(item =>
                item.ReinstatementRemovalEventId == invitation.ReinstatementRemovalEventId
                && item.Id != invitation.Id && item.AcceptedAtUtc == null && item.RevokedAtUtc == null)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.RevokedAtUtc,
                        item => (DateTimeOffset?)(item.CreatedAtUtc > now ? item.CreatedAtUtc : now))
                    .SetProperty(item => item.RevokedByUserId, (Guid?)recipientUserId),
                    cancellationToken);
        }
        else
        {
            database.HouseholdMemberships.Add(new HouseholdMembership
            {
                HouseholdId = invitation.HouseholdId,
                UserId = recipientUserId,
                Role = HouseholdRole.Member,
                Status = MembershipStatus.Active,
                JoinedAtUtc = now
            });
        }
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(InvitationAcceptanceStatus.Accepted,
            new HouseholdSummary(invitation.HouseholdId, householdName, HouseholdRole.Member.ToString()));
    }

    // Acceptance must hash the exact supplied token using the same algorithm.
    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private async Task<InvitationOperationStatus> LockManagerMembershipAsync(
        Guid userId, Guid householdId, CancellationToken cancellationToken)
    {
        // Follow the same lock order as household rename/delete/restore:
        // actor's user row, then the relevant household and membership.
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT 1 FROM "AspNetUsers"
            WHERE "Id" = {userId}
            FOR UPDATE
            """, cancellationToken);

        // Read and authorize from the actual locked membership, so a concurrent
        // activation cannot introduce an unlocked membership on a second read.
        var memberships = await database.HouseholdMemberships.FromSqlInterpolated(
            $"""
            SELECT m.*
            FROM household_memberships AS m
            INNER JOIN households AS h
                ON m.household_id = h.id
            WHERE m.user_id = {userId}
                AND m.household_id = {householdId}
                AND m.status = 'Active'
                AND h.deleted_at_utc IS NULL
            FOR UPDATE OF h, m
            """).AsNoTracking().ToListAsync(cancellationToken);

        var membership = memberships.SingleOrDefault();

        if (membership is null)
        {
            return InvitationOperationStatus.NotFound;
        }

        return membership.Role is HouseholdRole.Owner or HouseholdRole.Administrator
            ? InvitationOperationStatus.Success : InvitationOperationStatus.Forbidden;
    }

    private static HouseholdInvitationSummary Summarize(
        HouseholdInvitation invitation, DateTimeOffset now)
    {
        var status = invitation.AcceptedAtUtc != null ? "Accepted"
            : invitation.RevokedAtUtc != null ? "Revoked"
            : invitation.ExpiresAtUtc <= now ? "Expired" : "Pending";

        return new HouseholdInvitationSummary(invitation.Id, invitation.NormalizedEmail,
            invitation.PhoneNumber, invitation.CreatedAtUtc, invitation.ExpiresAtUtc,
            status, invitation.ReinstatementRemovalEventId is not null);
    }
}

public enum InvitationOperationStatus
{
    Success,
    NotFound,
    Forbidden,
    InvalidInput,
    Conflict
}

public record HouseholdInvitationSummary(
    Guid Id,
    string? Email,
    string? PhoneNumber,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string Status,
    bool IsReinstatement = false);

public record FormerHouseholdMemberSummary(Guid UserId, string DisplayName, string PreviousRole);

public record InvitationCreatedResponse(HouseholdInvitationSummary Invitation, string Token)
{
    // Avoid exposing a raw token when accidentally formatted as a string.
    public override string ToString() => $"{nameof(InvitationCreatedResponse)} (token redacted)";
}


public enum InvitationAcceptanceStatus
{
    Accepted,
    Unavailable,
    MembershipExists,
    DuplicateName
}

public sealed record InvitationAcceptanceResult(
    InvitationAcceptanceStatus Status, HouseholdSummary? Household = null);
