using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RootedHearths.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddContactVerificationChallenges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "contact_verification_challenges",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    destination = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    failed_attempts = table.Column<int>(type: "integer", nullable: false),
                    consumed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_contact_verification_challenges", x => x.id);
                    table.CheckConstraint("ck_contact_challenge_attempts", "failed_attempts BETWEEN 0 AND 5");
                    table.CheckConstraint("ck_contact_challenge_channel", "channel IN ('Email', 'Phone')");
                    table.CheckConstraint("ck_contact_challenge_consumption", "consumed_at_utc IS NULL OR\r\n(consumed_at_utc >= created_at_utc\r\nAND consumed_at_utc < expires_at_utc\r\nAND failed_attempts < 5)");
                    table.CheckConstraint("ck_contact_challenge_destination", "(channel = 'Email' AND destination ~ '[^[:space:]]')\r\nOR (channel = 'Phone' AND destination ~ '^[+][1-9][0-9]{1,14}$')");
                    table.CheckConstraint("ck_contact_challenge_exclusive_state", "consumed_at_utc IS NULL OR revoked_at_utc IS NULL");
                    table.CheckConstraint("ck_contact_challenge_expiry", "(channel = 'Email' AND expires_at_utc = created_at_utc + INTERVAL '30 minutes')\r\nOR (channel = 'Phone' AND expires_at_utc = created_at_utc + INTERVAL '5 minutes')");
                    table.CheckConstraint("ck_contact_challenge_revocation", "revoked_at_utc IS NULL OR revoked_at_utc >= created_at_utc");
                    table.ForeignKey(
                        name: "FK_contact_verification_challenges_AspNetUsers_user_id",
                        column: x => x.user_id,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_contact_verification_challenges_user_id_channel",
                table: "contact_verification_challenges",
                columns: new[] { "user_id", "channel" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "contact_verification_challenges");
        }
    }
}
