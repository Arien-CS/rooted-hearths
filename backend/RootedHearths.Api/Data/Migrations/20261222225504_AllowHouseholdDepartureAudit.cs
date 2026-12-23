using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RootedHearths.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AllowHouseholdDepartureAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_member_removal_not_self",
                table: "household_member_removal_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_member_removal_role",
                table: "household_member_removal_events");

            migrationBuilder.AddCheckConstraint(
                name: "ck_member_removal_role",
                table: "household_member_removal_events",
                sql: "previous_role IN ('Member', 'Administrator')\r\nOR (previous_role = 'Owner' AND actor_user_id = target_user_id)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_member_removal_role",
                table: "household_member_removal_events");

            migrationBuilder.AddCheckConstraint(
                name: "ck_member_removal_not_self",
                table: "household_member_removal_events",
                sql: "actor_user_id <> target_user_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_member_removal_role",
                table: "household_member_removal_events",
                sql: "previous_role IN ('Member', 'Administrator')");
        }
    }
}
