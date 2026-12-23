using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RootedHearths.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCalendarEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "calendar_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    household_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    location = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    is_all_day = table.Column<bool>(type: "boolean", nullable: false),
                    starts_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ends_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    time_zone_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    start_date = table.Column<DateOnly>(type: "date", nullable: true),
                    end_date_exclusive = table.Column<DateOnly>(type: "date", nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    deleted_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deleted_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_calendar_events", x => x.id);
                    table.CheckConstraint("ck_calendar_event_deletion", "(deleted_at_utc IS NULL AND deleted_by_user_id IS NULL)\r\nOR (deleted_at_utc IS NOT NULL AND deleted_by_user_id IS NOT NULL\r\n    AND deleted_at_utc >= created_at_utc\r\n    AND deleted_at_utc <= updated_at_utc)");
                    table.CheckConstraint("ck_calendar_event_revision", "revision >= 1");
                    table.CheckConstraint("ck_calendar_event_time", "(NOT is_all_day\r\n    AND starts_at_utc IS NOT NULL AND ends_at_utc IS NOT NULL\r\n    AND ends_at_utc > starts_at_utc\r\n    AND time_zone_id IS NOT NULL AND time_zone_id ~ '[^[:space:]]'\r\n    AND start_date IS NULL AND end_date_exclusive IS NULL)\r\nOR\r\n(is_all_day\r\n    AND starts_at_utc IS NULL AND ends_at_utc IS NULL\r\n    AND time_zone_id IS NULL\r\n    AND start_date IS NOT NULL AND end_date_exclusive IS NOT NULL\r\n    AND end_date_exclusive > start_date)");
                    table.CheckConstraint("ck_calendar_event_title", "title ~ '[^[:space:]]'");
                    table.CheckConstraint("ck_calendar_event_update_time", "updated_at_utc >= created_at_utc");
                    table.ForeignKey(
                        name: "FK_calendar_events_household_memberships_household_id_created_~",
                        columns: x => new { x.household_id, x.created_by_user_id },
                        principalTable: "household_memberships",
                        principalColumns: new[] { "household_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_calendar_events_household_memberships_household_id_deleted_~",
                        columns: x => new { x.household_id, x.deleted_by_user_id },
                        principalTable: "household_memberships",
                        principalColumns: new[] { "household_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_calendar_events_households_household_id",
                        column: x => x.household_id,
                        principalTable: "households",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_calendar_events_active_all_day",
                table: "calendar_events",
                columns: new[] { "household_id", "start_date" },
                filter: "deleted_at_utc IS NULL AND is_all_day");

            migrationBuilder.CreateIndex(
                name: "IX_calendar_events_active_timed",
                table: "calendar_events",
                columns: new[] { "household_id", "starts_at_utc" },
                filter: "deleted_at_utc IS NULL AND NOT is_all_day");

            migrationBuilder.CreateIndex(
                name: "IX_calendar_events_household_id_created_by_user_id",
                table: "calendar_events",
                columns: new[] { "household_id", "created_by_user_id" });

            migrationBuilder.CreateIndex(
                name: "IX_calendar_events_household_id_deleted_by_user_id",
                table: "calendar_events",
                columns: new[] { "household_id", "deleted_by_user_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "calendar_events");
        }
    }
}
