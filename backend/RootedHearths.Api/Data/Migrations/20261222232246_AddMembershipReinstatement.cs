using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RootedHearths.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMembershipReinstatement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "reinstatement_removal_event_id",
                table: "household_invitations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "UX_household_invitation_accepted_reinstatement",
                table: "household_invitations",
                column: "reinstatement_removal_event_id",
                unique: true,
                filter: "reinstatement_removal_event_id IS NOT NULL AND accepted_at_utc IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_household_invitations_household_member_removal_events_reins~",
                table: "household_invitations",
                column: "reinstatement_removal_event_id",
                principalTable: "household_member_removal_events",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_household_invitations_household_member_removal_events_reins~",
                table: "household_invitations");

            migrationBuilder.DropIndex(
                name: "UX_household_invitation_accepted_reinstatement",
                table: "household_invitations");

            migrationBuilder.DropColumn(
                name: "reinstatement_removal_event_id",
                table: "household_invitations");
        }
    }
}
