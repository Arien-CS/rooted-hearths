using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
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

    protected override void OnModelCreating(
        ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(user => user.DisplayName)
                .IsRequired()
                .HasMaxLength(100);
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
    }
}