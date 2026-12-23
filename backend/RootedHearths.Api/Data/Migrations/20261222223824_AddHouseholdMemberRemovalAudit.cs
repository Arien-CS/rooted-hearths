using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RootedHearths.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddHouseholdMemberRemovalAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "household_member_removal_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    household_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_household_member_removal_events", x => x.id);
                    table.CheckConstraint("ck_member_removal_not_self", "actor_user_id <> target_user_id");
                    table.CheckConstraint("ck_member_removal_role", "previous_role IN ('Member', 'Administrator')");
                    table.ForeignKey(
                        name: "FK_household_member_removal_events_households_household_id",
                        column: x => x.household_id,
                        principalTable: "households",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_household_member_removal_events_household_id_occurred_at_utc",
                table: "household_member_removal_events",
                columns: new[] { "household_id", "occurred_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "household_member_removal_events");
        }
    }
}
