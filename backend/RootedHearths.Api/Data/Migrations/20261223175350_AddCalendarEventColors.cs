using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RootedHearths.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCalendarEventColors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "color",
                table: "calendar_events",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "default");

            migrationBuilder.AddCheckConstraint(
                name: "ck_calendar_event_color",
                table: "calendar_events",
                sql: "color IN ('default', 'blue', 'sage', 'rose', 'amber', 'violet', 'teal')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_calendar_event_color",
                table: "calendar_events");

            migrationBuilder.DropColumn(
                name: "color",
                table: "calendar_events");
        }
    }
}
