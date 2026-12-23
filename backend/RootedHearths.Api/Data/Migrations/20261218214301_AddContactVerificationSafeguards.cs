using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RootedHearths.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddContactVerificationSafeguards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "contact_verification_audit_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    challenge_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    action = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_contact_verification_audit_events", x => x.id);
                    table.CheckConstraint("ck_contact_audit_action", "action IN ('ChallengeIssued', 'FailedConfirmation', 'ContactConfirmed')");
                    table.CheckConstraint("ck_contact_audit_channel", "channel IN ('Email', 'Phone')");
                    table.ForeignKey(
                        name: "FK_contact_verification_audit_events_AspNetUsers_user_id",
                        column: x => x.user_id,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "contact_verification_rate_limits",
                columns: table => new
                {
                    scope = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    scope_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    window_start_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    issued_count = table.Column<int>(type: "integer", nullable: false),
                    failed_count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_contact_verification_rate_limits", x => new { x.scope, x.scope_key, x.channel });
                    table.CheckConstraint("ck_contact_rate_channel", "channel IN ('Email', 'Phone')");
                    table.CheckConstraint("ck_contact_rate_counts", "issued_count BETWEEN 0 AND 5 AND failed_count BETWEEN 0 AND 10");
                    table.CheckConstraint("ck_contact_rate_scope", "(scope = 'Account' AND scope_key ~ '^[0-9a-f]{32}$')\r\nOR (scope = 'Destination' AND scope_key ~ '^[0-9A-F]{64}$')");
                });

            migrationBuilder.CreateIndex(
                name: "UX_AspNetUsers_VerifiedEmail",
                table: "AspNetUsers",
                column: "NormalizedEmail",
                unique: true,
                filter: "\"EmailConfirmed\" = TRUE");

            migrationBuilder.CreateIndex(
                name: "UX_AspNetUsers_VerifiedPhone",
                table: "AspNetUsers",
                column: "PhoneNumber",
                unique: true,
                filter: "\"PhoneNumberConfirmed\" = TRUE");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_verified_email",
                table: "AspNetUsers",
                sql: "NOT \"EmailConfirmed\" OR\r\n(\"Email\" IS NOT NULL AND \"Email\" ~ '[^[:space:]]'\r\nAND \"NormalizedEmail\" IS NOT NULL\r\nAND \"NormalizedEmail\" ~ '[^[:space:]]')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_user_verified_phone",
                table: "AspNetUsers",
                sql: "NOT \"PhoneNumberConfirmed\" OR\r\n(\"PhoneNumber\" IS NOT NULL\r\nAND \"PhoneNumber\" ~ '^[+][1-9][0-9]{1,14}$')");

            migrationBuilder.CreateIndex(
                name: "IX_contact_verification_audit_events_occurred_at_utc",
                table: "contact_verification_audit_events",
                column: "occurred_at_utc");

            migrationBuilder.CreateIndex(
                name: "IX_contact_verification_audit_events_user_id_occurred_at_utc",
                table: "contact_verification_audit_events",
                columns: new[] { "user_id", "occurred_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_contact_verification_rate_limits_window_start_utc",
                table: "contact_verification_rate_limits",
                column: "window_start_utc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "contact_verification_audit_events");

            migrationBuilder.DropTable(
                name: "contact_verification_rate_limits");

            migrationBuilder.DropIndex(
                name: "UX_AspNetUsers_VerifiedEmail",
                table: "AspNetUsers");

            migrationBuilder.DropIndex(
                name: "UX_AspNetUsers_VerifiedPhone",
                table: "AspNetUsers");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_verified_email",
                table: "AspNetUsers");

            migrationBuilder.DropCheckConstraint(
                name: "ck_user_verified_phone",
                table: "AspNetUsers");
        }
    }
}
