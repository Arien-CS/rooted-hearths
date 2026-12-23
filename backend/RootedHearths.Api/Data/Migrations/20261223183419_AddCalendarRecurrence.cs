using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RootedHearths.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCalendarRecurrence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "recurrence_count",
                table: "calendar_events",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "recurrence_frequency",
                table: "calendar_events",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "recurrence_interval",
                table: "calendar_events",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "recurrence_until_date",
                table: "calendar_events",
                type: "date",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_calendar_event_recurrence",
                table: "calendar_events",
                sql: "(recurrence_frequency IS NULL AND recurrence_interval IS NULL\r\n    AND recurrence_count IS NULL AND recurrence_until_date IS NULL)\r\nOR\r\n(recurrence_frequency IS NOT NULL\r\n    AND recurrence_frequency IN ('daily', 'weekly', 'monthly', 'yearly')\r\n    AND recurrence_interval IS NOT NULL AND recurrence_interval BETWEEN 1 AND 366\r\n    AND (recurrence_count IS NULL OR recurrence_count BETWEEN 1 AND 1000)\r\n    AND (recurrence_until_date IS NULL OR\r\n        (recurrence_count IS NULL AND recurrence_until_date > DATE '0001-01-01'\r\n            AND recurrence_until_date < DATE '9999-12-31')))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calendar_event_recurrence_duration",
                table: "calendar_events",
                sql: "recurrence_frequency IS NULL\r\nOR (is_all_day AND end_date_exclusive - start_date BETWEEN 1 AND 31)\r\nOR (NOT is_all_day AND ends_at_utc - starts_at_utc > INTERVAL '0 seconds'\r\n    AND ends_at_utc - starts_at_utc <= INTERVAL '31 days')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_calendar_event_recurrence",
                table: "calendar_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_calendar_event_recurrence_duration",
                table: "calendar_events");

            migrationBuilder.DropColumn(
                name: "recurrence_count",
                table: "calendar_events");

            migrationBuilder.DropColumn(
                name: "recurrence_frequency",
                table: "calendar_events");

            migrationBuilder.DropColumn(
                name: "recurrence_interval",
                table: "calendar_events");

            migrationBuilder.DropColumn(
                name: "recurrence_until_date",
                table: "calendar_events");
        }
    }
}
