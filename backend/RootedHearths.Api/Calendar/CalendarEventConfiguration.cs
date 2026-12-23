using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RootedHearths.Api.Households;

namespace RootedHearths.Api.Calendar;

public sealed class CalendarEventConfiguration : IEntityTypeConfiguration<CalendarEvent>
{
    public void Configure(EntityTypeBuilder<CalendarEvent> entity)
    {
        entity.ToTable("calendar_events", table =>
        {
            table.HasCheckConstraint("ck_calendar_event_title",
                "title ~ '[^[:space:]]'");
            table.HasCheckConstraint("ck_calendar_event_color", CalendarEventColors.CheckConstraint);
            table.HasCheckConstraint("ck_calendar_event_visibility", CalendarEventVisibility.CheckConstraint);
            table.HasCheckConstraint("ck_calendar_event_time",
                """
                (NOT is_all_day
                    AND starts_at_utc IS NOT NULL AND ends_at_utc IS NOT NULL
                    AND ends_at_utc > starts_at_utc
                    AND time_zone_id IS NOT NULL AND time_zone_id ~ '[^[:space:]]'
                    AND start_date IS NULL AND end_date_exclusive IS NULL)
                OR
                (is_all_day
                    AND starts_at_utc IS NULL AND ends_at_utc IS NULL
                    AND time_zone_id IS NULL
                    AND start_date IS NOT NULL AND end_date_exclusive IS NOT NULL
                    AND end_date_exclusive > start_date)
                """);
            table.HasCheckConstraint("ck_calendar_event_recurrence", CalendarRecurrenceRule.CheckConstraint);
            table.HasCheckConstraint("ck_calendar_event_recurrence_duration", CalendarRecurrenceRule.DurationCheckConstraint);
            table.HasCheckConstraint("ck_calendar_event_revision", "revision >= 1");
            table.HasCheckConstraint("ck_calendar_event_update_time",
                "updated_at_utc >= created_at_utc");
            table.HasCheckConstraint("ck_calendar_event_deletion",
                """
                (deleted_at_utc IS NULL AND deleted_by_user_id IS NULL)
                OR (deleted_at_utc IS NOT NULL AND deleted_by_user_id IS NOT NULL
                    AND deleted_at_utc >= created_at_utc
                    AND deleted_at_utc <= updated_at_utc)
                """);
        });

        entity.HasKey(item => item.Id);
        entity.Property(item => item.Id).HasColumnName("id");
        entity.Property(item => item.HouseholdId).HasColumnName("household_id");
        entity.Property(item => item.Title).HasColumnName("title").IsRequired().HasMaxLength(160);
        entity.Property(item => item.Description).HasColumnName("description").HasMaxLength(4000);
        entity.Property(item => item.Location).HasColumnName("location").HasMaxLength(300);
        entity.Property(item => item.Color).HasColumnName("color").IsRequired()
            .HasMaxLength(CalendarEventColors.MaxLength).HasDefaultValue(CalendarEventColors.Default);
        entity.Property(item => item.Visibility).HasColumnName("visibility").IsRequired()
            .HasMaxLength(CalendarEventVisibility.MaxLength).HasDefaultValue(CalendarEventVisibility.Shared);
        entity.Property(item => item.IsAllDay).HasColumnName("is_all_day");
        entity.Property(item => item.StartsAtUtc).HasColumnName("starts_at_utc");
        entity.Property(item => item.EndsAtUtc).HasColumnName("ends_at_utc");
        entity.Property(item => item.TimeZoneId).HasColumnName("time_zone_id").HasMaxLength(128);
        entity.Property(item => item.StartDate).HasColumnName("start_date").HasColumnType("date");
        entity.Property(item => item.EndDateExclusive).HasColumnName("end_date_exclusive").HasColumnType("date");
        entity.Property(item => item.RecurrenceFrequency).HasColumnName("recurrence_frequency")
            .HasMaxLength(CalendarRecurrenceRule.FrequencyMaxLength);
        entity.Property(item => item.RecurrenceInterval).HasColumnName("recurrence_interval");
        entity.Property(item => item.RecurrenceCount).HasColumnName("recurrence_count");
        entity.Property(item => item.RecurrenceUntilDate).HasColumnName("recurrence_until_date").HasColumnType("date");
        entity.Property(item => item.CreatedByUserId).HasColumnName("created_by_user_id");
        entity.Property(item => item.CreatedAtUtc).HasColumnName("created_at_utc");
        entity.Property(item => item.UpdatedAtUtc).HasColumnName("updated_at_utc");
        entity.Property(item => item.Revision).HasColumnName("revision").IsConcurrencyToken();
        entity.Property(item => item.DeletedAtUtc).HasColumnName("deleted_at_utc");
        entity.Property(item => item.DeletedByUserId).HasColumnName("deleted_by_user_id");

        entity.HasOne(item => item.Household).WithMany()
            .HasForeignKey(item => item.HouseholdId).OnDelete(DeleteBehavior.Restrict);

        // Historical creators/deleters must belong to this same household.
        // A foreign key alone cannot prove active membership; the API must check it.
        entity.HasOne<HouseholdMembership>().WithMany()
            .HasForeignKey(item => new { item.HouseholdId, item.CreatedByUserId })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<HouseholdMembership>().WithMany()
            .HasForeignKey(item => new { item.HouseholdId, item.DeletedByUserId })
            .IsRequired(false).OnDelete(DeleteBehavior.Restrict);

        entity.HasIndex(item => new { item.HouseholdId, item.StartsAtUtc })
            .HasDatabaseName("IX_calendar_events_active_timed")
            .HasFilter("deleted_at_utc IS NULL AND NOT is_all_day");
        entity.HasIndex(item => new { item.HouseholdId, item.StartDate })
            .HasDatabaseName("IX_calendar_events_active_all_day")
            .HasFilter("deleted_at_utc IS NULL AND is_all_day");
    }
}
