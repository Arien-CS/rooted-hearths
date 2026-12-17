using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RootedHearths.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddHouseholdInvitations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "household_invitations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    household_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    normalized_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    phone_number = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    accepted_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    accepted_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    revoked_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_household_invitations", x => x.id);
                    table.CheckConstraint("ck_invitation_acceptance_time", "accepted_at_utc IS NULL\r\nOR (accepted_at_utc >= created_at_utc AND accepted_at_utc < expires_at_utc)");
                    table.CheckConstraint("ck_invitation_accepted_fields", "(accepted_at_utc IS NULL AND accepted_by_user_id IS NULL)\r\nOR (accepted_at_utc IS NOT NULL AND accepted_by_user_id IS NOT NULL)");
                    table.CheckConstraint("ck_invitation_contact", "(normalized_email IS NOT NULL OR phone_number IS NOT NULL)\r\nAND (normalized_email IS NULL OR normalized_email ~ '[^[:space:]]')");
                    table.CheckConstraint("ck_invitation_exclusive_state", "accepted_at_utc IS NULL OR revoked_at_utc IS NULL");
                    table.CheckConstraint("ck_invitation_expiry_window", "expires_at_utc >= created_at_utc + INTERVAL '1 hour'\r\nAND expires_at_utc <= created_at_utc + INTERVAL '168 hours'");
                    table.CheckConstraint("ck_invitation_phone", "phone_number IS NULL OR phone_number ~ '^[+][1-9][0-9]{1,14}$'");
                    table.CheckConstraint("ck_invitation_revocation_time", "revoked_at_utc IS NULL OR revoked_at_utc >= created_at_utc");
                    table.CheckConstraint("ck_invitation_revoked_fields", "(revoked_at_utc IS NULL AND revoked_by_user_id IS NULL)\r\nOR (revoked_at_utc IS NOT NULL AND revoked_by_user_id IS NOT NULL)");
                    table.CheckConstraint("ck_invitation_token_hash", "token_hash ~ '^[0-9A-F]{64}$'");
                    table.ForeignKey(
                        name: "FK_household_invitations_AspNetUsers_accepted_by_user_id",
                        column: x => x.accepted_by_user_id,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_household_invitations_AspNetUsers_created_by_user_id",
                        column: x => x.created_by_user_id,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_household_invitations_AspNetUsers_revoked_by_user_id",
                        column: x => x.revoked_by_user_id,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_household_invitations_households_household_id",
                        column: x => x.household_id,
                        principalTable: "households",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_household_invitations_accepted_by_user_id",
                table: "household_invitations",
                column: "accepted_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_household_invitations_created_by_user_id",
                table: "household_invitations",
                column: "created_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_household_invitations_household_id",
                table: "household_invitations",
                column: "household_id");

            migrationBuilder.CreateIndex(
                name: "IX_household_invitations_revoked_by_user_id",
                table: "household_invitations",
                column: "revoked_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_household_invitations_token_hash",
                table: "household_invitations",
                column: "token_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "household_invitations");
        }
    }
}
