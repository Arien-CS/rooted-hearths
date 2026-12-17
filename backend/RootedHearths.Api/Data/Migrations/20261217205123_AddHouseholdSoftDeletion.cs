using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RootedHearths.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddHouseholdSoftDeletion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deleted_at_utc",
                table: "households",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "deleted_by_user_id",
                table: "households",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_household_deletion",
                table: "households",
                sql: "(deleted_at_utc IS NULL AND deleted_by_user_id IS NULL)\r\nOR\r\n(deleted_at_utc IS NOT NULL AND deleted_by_user_id IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_household_deletion",
                table: "households");

            migrationBuilder.DropColumn(
                name: "deleted_at_utc",
                table: "households");

            migrationBuilder.DropColumn(
                name: "deleted_by_user_id",
                table: "households");
        }
    }
}
