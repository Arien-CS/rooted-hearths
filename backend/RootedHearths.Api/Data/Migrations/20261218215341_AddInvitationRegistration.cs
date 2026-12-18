using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RootedHearths.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddInvitationRegistration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsRegistrationPending",
                table: "AspNetUsers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "pending_registrations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    invitation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_pending_registrations", x => x.id);
                    table.CheckConstraint("ck_registration_cancellation_time", "cancelled_at_utc IS NULL OR cancelled_at_utc >= created_at_utc");
                    table.CheckConstraint("ck_registration_completion_time", "completed_at_utc IS NULL OR\r\n(completed_at_utc >= created_at_utc AND completed_at_utc < expires_at_utc)");
                    table.CheckConstraint("ck_registration_exclusive_state", "completed_at_utc IS NULL OR cancelled_at_utc IS NULL");
                    table.CheckConstraint("ck_registration_expiry", "expires_at_utc = created_at_utc + INTERVAL '24 hours'");
                    table.CheckConstraint("ck_registration_session_hash", "(completed_at_utc IS NULL AND cancelled_at_utc IS NULL\r\n AND session_token_hash IS NOT NULL AND session_token_hash ~ '^[0-9A-F]{64}$')\r\nOR ((completed_at_utc IS NOT NULL OR cancelled_at_utc IS NOT NULL)\r\n    AND session_token_hash IS NULL)");
                    table.ForeignKey(
                        name: "FK_pending_registrations_AspNetUsers_user_id",
                        column: x => x.user_id,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_pending_registrations_household_invitations_invitation_id",
                        column: x => x.invitation_id,
                        principalTable: "household_invitations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_pending_registration",
                table: "AspNetUsers",
                sql: "NOT \"IsRegistrationPending\" OR\r\n(\"PasswordHash\" IS NULL\r\nAND \"Email\" IS NOT NULL AND \"Email\" ~ '[^[:space:]]'\r\nAND \"NormalizedEmail\" IS NOT NULL AND \"NormalizedEmail\" ~ '[^[:space:]]'\r\nAND \"PhoneNumber\" IS NOT NULL\r\nAND \"PhoneNumber\" ~ '^[+][1-9][0-9]{1,14}$')");

            migrationBuilder.CreateIndex(
                name: "IX_pending_registrations_expires_at_utc",
                table: "pending_registrations",
                column: "expires_at_utc");

            migrationBuilder.CreateIndex(
                name: "IX_pending_registrations_invitation_id",
                table: "pending_registrations",
                column: "invitation_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_pending_registrations_session_token_hash",
                table: "pending_registrations",
                column: "session_token_hash",
                unique: true,
                filter: "session_token_hash IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_pending_registrations_user_id",
                table: "pending_registrations",
                column: "user_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pending_registrations");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_pending_registration",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "IsRegistrationPending",
                table: "AspNetUsers");
        }
    }
}
