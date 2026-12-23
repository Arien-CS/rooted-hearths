using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using RootedHearths.Api.Calendar;
using RootedHearths.Api.Households;
using RootedHearths.Api.Identity;

namespace RootedHearths.Api.Data;

public class RootedHearthsDbContext
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>
{
    public RootedHearthsDbContext(
        DbContextOptions<RootedHearthsDbContext> options)
        : base(options)
    {
    }

    public DbSet<Household> Households => Set<Household>();

    public DbSet<HouseholdMembership> HouseholdMemberships
        => Set<HouseholdMembership>();

    public DbSet<HouseholdMemberRemovalEvent> HouseholdMemberRemovalEvents
        => Set<HouseholdMemberRemovalEvent>();

    public DbSet<HouseholdInvitation> HouseholdInvitations
        => Set<HouseholdInvitation>();

    public DbSet<ContactVerificationChallenge> ContactVerificationChallenges
        => Set<ContactVerificationChallenge>();

    public DbSet<ContactVerificationRateLimit> ContactVerificationRateLimits
        => Set<ContactVerificationRateLimit>();

    public DbSet<ContactVerificationAuditEvent> ContactVerificationAuditEvents
        => Set<ContactVerificationAuditEvent>();

    public DbSet<PendingRegistration> PendingRegistrations => Set<PendingRegistration>();

    public DbSet<CalendarEvent> CalendarEvents => Set<CalendarEvent>();

    protected override void OnModelCreating(
        ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfiguration(new CalendarEventConfiguration());

        builder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(user => user.DisplayName)
                .IsRequired()
                .HasMaxLength(100);

            entity.Property(user => user.IsRegistrationPending)
                .HasDefaultValue(false);

            entity.ToTable("AspNetUsers", table =>
            {
                table.HasCheckConstraint(
                    "ck_user_pending_registration",
                    """
                    NOT "IsRegistrationPending" OR
                    ("PasswordHash" IS NULL
                    AND "Email" IS NOT NULL AND "Email" ~ '[^[:space:]]'
                    AND "NormalizedEmail" IS NOT NULL AND "NormalizedEmail" ~ '[^[:space:]]'
                    AND "PhoneNumber" IS NOT NULL
                    AND "PhoneNumber" ~ '^[+][1-9][0-9]{1,14}$')
                    """);

                table.HasCheckConstraint(
                    "ck_user_verified_email",
                    """
                    NOT "EmailConfirmed" OR
                    ("Email" IS NOT NULL AND "Email" ~ '[^[:space:]]'
                    AND "NormalizedEmail" IS NOT NULL
                    AND "NormalizedEmail" ~ '[^[:space:]]')
                    """);

                table.HasCheckConstraint(
                    "ck_user_verified_phone",
                    """
                    NOT "PhoneNumberConfirmed" OR
                    ("PhoneNumber" IS NOT NULL
                    AND "PhoneNumber" ~ '^[+][1-9][0-9]{1,14}$')
                    """);
            });

            // Keep Identity's existing non-unique EmailIndex for account lookup.
            // These separate indexes reserve contacts only for verified accounts.
            entity.HasIndex(user => user.NormalizedEmail, "VerifiedEmailIndex")
                .HasDatabaseName("UX_AspNetUsers_VerifiedEmail")
                .IsUnique()
                .HasFilter("\"EmailConfirmed\" = TRUE");

            entity.HasIndex(user => user.PhoneNumber, "VerifiedPhoneIndex")
                .HasDatabaseName("UX_AspNetUsers_VerifiedPhone")
                .IsUnique()
                .HasFilter("\"PhoneNumberConfirmed\" = TRUE");
        });

        builder.Entity<PendingRegistration>(entity =>
        {
            entity.ToTable("pending_registrations", table =>
            {
                table.HasCheckConstraint("ck_registration_expiry",
                    "expires_at_utc = created_at_utc + INTERVAL '24 hours'");
                table.HasCheckConstraint("ck_registration_exclusive_state",
                    "completed_at_utc IS NULL OR cancelled_at_utc IS NULL");
                table.HasCheckConstraint("ck_registration_completion_time",
                    """
                    completed_at_utc IS NULL OR
                    (completed_at_utc >= created_at_utc AND completed_at_utc < expires_at_utc)
                    """);
                table.HasCheckConstraint("ck_registration_cancellation_time",
                    "cancelled_at_utc IS NULL OR cancelled_at_utc >= created_at_utc");
                table.HasCheckConstraint("ck_registration_session_hash",
                    """
                    (completed_at_utc IS NULL AND cancelled_at_utc IS NULL
                     AND session_token_hash IS NOT NULL AND session_token_hash ~ '^[0-9A-F]{64}$')
                    OR ((completed_at_utc IS NOT NULL OR cancelled_at_utc IS NOT NULL)
                        AND session_token_hash IS NULL)
                    """);
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Id).HasColumnName("id");
            entity.Property(item => item.UserId).HasColumnName("user_id");
            entity.Property(item => item.InvitationId).HasColumnName("invitation_id");
            entity.Property(item => item.SessionTokenHash).HasColumnName("session_token_hash").HasMaxLength(64);
            entity.Property(item => item.CreatedAtUtc).HasColumnName("created_at_utc");
            entity.Property(item => item.ExpiresAtUtc).HasColumnName("expires_at_utc");
            entity.Property(item => item.CompletedAtUtc).HasColumnName("completed_at_utc");
            entity.Property(item => item.CancelledAtUtc).HasColumnName("cancelled_at_utc");
            entity.HasIndex(item => item.UserId).IsUnique();
            entity.HasIndex(item => item.InvitationId).IsUnique();
            entity.HasIndex(item => item.SessionTokenHash).IsUnique()
                .HasFilter("session_token_hash IS NOT NULL");
            entity.HasIndex(item => item.ExpiresAtUtc);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(item => item.UserId)
                .IsRequired().OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<HouseholdInvitation>().WithMany().HasForeignKey(item => item.InvitationId)
                .IsRequired().OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ContactVerificationRateLimit>(entity =>
        {
            entity.ToTable("contact_verification_rate_limits", table =>
            {
                table.HasCheckConstraint("ck_contact_rate_scope",
                    """
                    (scope = 'Account' AND scope_key ~ '^[0-9a-f]{32}$')
                    OR (scope = 'Destination' AND scope_key ~ '^[0-9A-F]{64}$')
                    """);
                table.HasCheckConstraint("ck_contact_rate_channel",
                    "channel IN ('Email', 'Phone')");
                table.HasCheckConstraint("ck_contact_rate_counts",
                    "issued_count BETWEEN 0 AND 5 AND failed_count BETWEEN 0 AND 10");
            });
            entity.HasKey(item => new { item.Scope, item.ScopeKey, item.Channel });
            entity.Property(item => item.Scope).HasColumnName("scope")
                .HasConversion<string>().HasMaxLength(16);
            entity.Property(item => item.ScopeKey).HasColumnName("scope_key").HasMaxLength(64);
            entity.Property(item => item.Channel).HasColumnName("channel")
                .HasConversion<string>().HasMaxLength(10);
            entity.Property(item => item.WindowStartUtc).HasColumnName("window_start_utc");
            entity.Property(item => item.IssuedCount).HasColumnName("issued_count");
            entity.Property(item => item.FailedCount).HasColumnName("failed_count");
            entity.HasIndex(item => item.WindowStartUtc);
        });

        builder.Entity<ContactVerificationAuditEvent>(entity =>
        {
            entity.ToTable("contact_verification_audit_events", table =>
            {
                table.HasCheckConstraint("ck_contact_audit_channel",
                    "channel IN ('Email', 'Phone')");
                table.HasCheckConstraint("ck_contact_audit_action",
                    "action IN ('ChallengeIssued', 'FailedConfirmation', 'ContactConfirmed')");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Id).HasColumnName("id");
            entity.Property(item => item.UserId).HasColumnName("user_id");
            entity.Property(item => item.ChallengeId).HasColumnName("challenge_id");
            entity.Property(item => item.Channel).HasColumnName("channel")
                .HasConversion<string>().HasMaxLength(10);
            entity.Property(item => item.Action).HasColumnName("action")
                .HasConversion<string>().HasMaxLength(24);
            entity.Property(item => item.OccurredAtUtc).HasColumnName("occurred_at_utc");
            entity.HasIndex(item => new { item.UserId, item.OccurredAtUtc });
            entity.HasIndex(item => item.OccurredAtUtc);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(item => item.UserId)
                .IsRequired().OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ContactVerificationChallenge>(entity =>
        {
            entity.ToTable("contact_verification_challenges", table =>
            {
                table.HasCheckConstraint(
                    "ck_contact_challenge_channel",
                    "channel IN ('Email', 'Phone')");

                table.HasCheckConstraint(
                    "ck_contact_challenge_destination",
                    """
                    (channel = 'Email' AND destination ~ '[^[:space:]]')
                    OR (channel = 'Phone' AND destination ~ '^[+][1-9][0-9]{1,14}$')
                    """);

                table.HasCheckConstraint(
                    "ck_contact_challenge_expiry",
                    """
                    (channel = 'Email' AND expires_at_utc = created_at_utc + INTERVAL '30 minutes')
                    OR (channel = 'Phone' AND expires_at_utc = created_at_utc + INTERVAL '5 minutes')
                    """);

                table.HasCheckConstraint(
                    "ck_contact_challenge_attempts",
                    "failed_attempts BETWEEN 0 AND 5");

                table.HasCheckConstraint(
                    "ck_contact_challenge_exclusive_state",
                    "consumed_at_utc IS NULL OR revoked_at_utc IS NULL");

                table.HasCheckConstraint(
                    "ck_contact_challenge_consumption",
                    """
                    consumed_at_utc IS NULL OR
                    (consumed_at_utc >= created_at_utc
                    AND consumed_at_utc < expires_at_utc
                    AND failed_attempts < 5)
                    """);

                table.HasCheckConstraint(
                    "ck_contact_challenge_revocation",
                    "revoked_at_utc IS NULL OR revoked_at_utc >= created_at_utc");
            });

            entity.HasKey(challenge => challenge.Id);

            entity.Property(challenge => challenge.Id)
                .HasColumnName("id");
            entity.Property(challenge => challenge.UserId)
                .HasColumnName("user_id");
            entity.Property(challenge => challenge.Channel)
                .HasColumnName("channel")
                .HasConversion<string>()
                .HasMaxLength(10);
            entity.Property(challenge => challenge.Destination)
                .HasColumnName("destination")
                .IsRequired()
                .HasMaxLength(256);
            entity.Property(challenge => challenge.CreatedAtUtc)
                .HasColumnName("created_at_utc");
            entity.Property(challenge => challenge.ExpiresAtUtc)
                .HasColumnName("expires_at_utc");
            entity.Property(challenge => challenge.FailedAttempts)
                .HasColumnName("failed_attempts");
            entity.Property(challenge => challenge.ConsumedAtUtc)
                .HasColumnName("consumed_at_utc");
            entity.Property(challenge => challenge.RevokedAtUtc)
                .HasColumnName("revoked_at_utc");

            // One current challenge per account and channel. Issuance will rotate
            // the challenge ID in a transaction, invalidating superseded secrets.
            entity.HasIndex(challenge => new { challenge.UserId, challenge.Channel })
                .IsUnique();

            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(challenge => challenge.UserId)
                .IsRequired()
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Household>(entity =>
        {
            entity.ToTable("households", table =>
            {
                table.HasCheckConstraint(
                    "ck_household_deletion",
                    """
                    (deleted_at_utc IS NULL AND deleted_by_user_id IS NULL)
                    OR
                    (deleted_at_utc IS NOT NULL AND deleted_by_user_id IS NOT NULL)
                    """);
            });
            entity.HasKey(household => household.Id);

            entity.Property(household => household.Id)
                .HasColumnName("id");

            entity.Property(household => household.Name)
                .HasColumnName("name")
                .IsRequired()
                .HasMaxLength(120);

            entity.Property(household => household.CreatedAtUtc)
                .HasColumnName("created_at_utc");
            
            entity.Property(household => household.DeletedAtUtc)
                .HasColumnName("deleted_at_utc");

            entity.Property(household => household.DeletedByUserId)
                .HasColumnName("deleted_by_user_id");
        });

        builder.Entity<HouseholdMembership>(entity =>
        {
            entity.ToTable("household_memberships", table =>
            {
                table.HasCheckConstraint(
                    "ck_membership_role",
                    "role IN ('Member', 'Administrator', 'Owner')");

                table.HasCheckConstraint(
                    "ck_membership_status",
                    "status IN ('Inactive', 'Active', 'Revoked')");
            });

            entity.HasKey(membership => new
            {
                membership.HouseholdId,
                membership.UserId
            });

            entity.Property(membership => membership.HouseholdId)
                .HasColumnName("household_id");

            entity.Property(membership => membership.UserId)
                .HasColumnName("user_id");

            entity.Property(membership => membership.Role)
                .HasColumnName("role")
                .HasConversion<string>()
                .HasMaxLength(20);

            entity.Property(membership => membership.Status)
                .HasColumnName("status")
                .HasConversion<string>()
                .HasMaxLength(20);

            entity.Property(membership => membership.JoinedAtUtc)
                .HasColumnName("joined_at_utc");

            entity.HasOne(membership => membership.Household)
                .WithMany(household => household.Memberships)
                .HasForeignKey(membership => membership.HouseholdId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(membership => membership.User)
                .WithMany()
                .HasForeignKey(membership => membership.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<HouseholdMemberRemovalEvent>(entity =>
        {
            entity.ToTable("household_member_removal_events", table =>
            {
                // Equal actor and target identify a voluntary departure.
                // Owners may only appear in audit rows for self-departure.
                table.HasCheckConstraint("ck_member_removal_role",
                    """
                    previous_role IN ('Member', 'Administrator')
                    OR (previous_role = 'Owner' AND actor_user_id = target_user_id)
                    """);
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Id).HasColumnName("id");
            entity.Property(item => item.HouseholdId).HasColumnName("household_id");
            entity.Property(item => item.ActorUserId).HasColumnName("actor_user_id");
            entity.Property(item => item.TargetUserId).HasColumnName("target_user_id");
            entity.Property(item => item.PreviousRole).HasColumnName("previous_role")
                .HasConversion<string>().HasMaxLength(20);
            entity.Property(item => item.OccurredAtUtc).HasColumnName("occurred_at_utc");
            entity.HasIndex(item => new { item.HouseholdId, item.OccurredAtUtc });

            // Account identifiers are audit metadata, not navigation properties.
            // Future account erasure and permanent household deletion need a retention policy.
            entity.HasOne<Household>().WithMany().HasForeignKey(item => item.HouseholdId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<HouseholdInvitation>(entity =>
        {
            entity.ToTable("household_invitations", table =>
            {
                table.HasCheckConstraint(
                    "ck_invitation_contact",
                    """
                    (normalized_email IS NOT NULL OR phone_number IS NOT NULL)
                    AND (normalized_email IS NULL OR normalized_email ~ '[^[:space:]]')
                    """);

                table.HasCheckConstraint(
                    "ck_invitation_phone",
                    "phone_number IS NULL OR phone_number ~ '^[+][1-9][0-9]{1,14}$'");

                table.HasCheckConstraint(
                    "ck_invitation_token_hash",
                    "token_hash ~ '^[0-9A-F]{64}$'");

                table.HasCheckConstraint(
                    "ck_invitation_expiry_window",
                    """
                    expires_at_utc >= created_at_utc + INTERVAL '1 hour'
                    AND expires_at_utc <= created_at_utc + INTERVAL '168 hours'
                    """);

                table.HasCheckConstraint(
                    "ck_invitation_accepted_fields",
                    """
                    (accepted_at_utc IS NULL AND accepted_by_user_id IS NULL)
                    OR (accepted_at_utc IS NOT NULL AND accepted_by_user_id IS NOT NULL)
                    """);

                table.HasCheckConstraint(
                    "ck_invitation_revoked_fields",
                    """
                    (revoked_at_utc IS NULL AND revoked_by_user_id IS NULL)
                    OR (revoked_at_utc IS NOT NULL AND revoked_by_user_id IS NOT NULL)
                    """);

                table.HasCheckConstraint(
                    "ck_invitation_exclusive_state",
                    "accepted_at_utc IS NULL OR revoked_at_utc IS NULL");

                table.HasCheckConstraint(
                    "ck_invitation_acceptance_time",
                    """
                    accepted_at_utc IS NULL
                    OR (accepted_at_utc >= created_at_utc AND accepted_at_utc < expires_at_utc)
                    """);

                table.HasCheckConstraint(
                    "ck_invitation_revocation_time",
                    "revoked_at_utc IS NULL OR revoked_at_utc >= created_at_utc");
            });

            entity.HasKey(invitation => invitation.Id);

            entity.Property(invitation => invitation.Id)
                .HasColumnName("id");

            entity.Property(invitation => invitation.HouseholdId)
                .HasColumnName("household_id");

            entity.Property(invitation => invitation.CreatedByUserId)
                .HasColumnName("created_by_user_id");

            entity.Property(invitation => invitation.ReinstatementRemovalEventId)
                .HasColumnName("reinstatement_removal_event_id");

            // A removal may be reversed at most once, regardless of how many
            // fresh invitations were issued for it.
            entity.HasIndex(invitation => invitation.ReinstatementRemovalEventId)
                .HasDatabaseName("UX_household_invitation_accepted_reinstatement")
                .IsUnique()
                .HasFilter("reinstatement_removal_event_id IS NOT NULL AND accepted_at_utc IS NOT NULL");

            entity.HasOne<HouseholdMemberRemovalEvent>()
                .WithMany()
                .HasForeignKey(invitation => invitation.ReinstatementRemovalEventId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.Property(invitation => invitation.NormalizedEmail)
                .HasColumnName("normalized_email")
                .HasMaxLength(256);

            entity.Property(invitation => invitation.PhoneNumber)
                .HasColumnName("phone_number")
                .HasMaxLength(16);

            entity.Property(invitation => invitation.TokenHash)
                .HasColumnName("token_hash")
                .IsRequired()
                .HasMaxLength(64);

            entity.Property(invitation => invitation.CreatedAtUtc)
                .HasColumnName("created_at_utc");

            entity.Property(invitation => invitation.ExpiresAtUtc)
                .HasColumnName("expires_at_utc");

            entity.Property(invitation => invitation.AcceptedAtUtc)
                .HasColumnName("accepted_at_utc");

            entity.Property(invitation => invitation.AcceptedByUserId)
                .HasColumnName("accepted_by_user_id");

            entity.Property(invitation => invitation.RevokedAtUtc)
                .HasColumnName("revoked_at_utc");

            entity.Property(invitation => invitation.RevokedByUserId)
                .HasColumnName("revoked_by_user_id");

            entity.HasIndex(invitation => invitation.TokenHash)
                .IsUnique();

            entity.HasOne(invitation => invitation.Household)
                .WithMany()
                .HasForeignKey(invitation => invitation.HouseholdId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(invitation => invitation.CreatedByUserId)
                .IsRequired()
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(invitation => invitation.AcceptedByUserId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(invitation => invitation.RevokedByUserId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}