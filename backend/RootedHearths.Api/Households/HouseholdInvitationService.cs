using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using RootedHearths.Api.Data;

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
                    : invitation.ExpiresAtUtc <= now ? "Expired" : "Pending"))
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
            || !TryNormalizeEmail(email, out var normalizedEmail)
            || !IsCanonicalPhone(phoneNumber))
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

    private bool TryNormalizeEmail(string? email, out string? normalized)
    {
        normalized = null;

        if (email is null)
        {
            return true;
        }

        var trimmed = email.Trim();

        if (trimmed.Length is < 1 or > 256
            || trimmed.Any(char.IsControl)
            || !MailAddress.TryCreate(trimmed, out var address)
            || !string.Equals(address.Address, trimmed, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            normalized = normalizer.NormalizeEmail(trimmed);
        }
        catch (ArgumentException)
        {
            return false;
        }

        return normalized is { Length: <= 256 }
            && !string.IsNullOrWhiteSpace(normalized);
    }

    private static bool IsCanonicalPhone(string? phone)
    {
        if (phone is null)
        {
            return true;
        }

        if (phone.Length is < 3 or > 16
            || phone[0] != '+' || phone[1] is < '1' or > '9')
        {
            return false;
        }

        return !phone.Skip(2).Any(character => character is < '0' or > '9');
    }

    private static HouseholdInvitationSummary Summarize(
        HouseholdInvitation invitation, DateTimeOffset now)
    {
        var status = invitation.AcceptedAtUtc != null ? "Accepted"
            : invitation.RevokedAtUtc != null ? "Revoked"
            : invitation.ExpiresAtUtc <= now ? "Expired" : "Pending";

        return new HouseholdInvitationSummary(invitation.Id, invitation.NormalizedEmail,
            invitation.PhoneNumber, invitation.CreatedAtUtc, invitation.ExpiresAtUtc,
            status);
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
    string Status);

public record InvitationCreatedResponse(HouseholdInvitationSummary Invitation, string Token)
{
    // Avoid exposing a raw token when accidentally formatted as a string.
    public override string ToString() => $"{nameof(InvitationCreatedResponse)} (token redacted)";
}
