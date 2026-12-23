using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RootedHearths.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCalendarEventVisibility : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "visibility",
                table: "calendar_events",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "shared");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calendar_event_visibility",
                table: "calendar_events",
                sql: "visibility IN ('shared', 'private')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_calendar_event_visibility",
                table: "calendar_events");

            migrationBuilder.DropColumn(
                name: "visibility",
                table: "calendar_events");
        }
    }
}
