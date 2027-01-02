using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StudentSync.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TemporaryPasswordDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "TemporaryPasswordSetAtUtc",
                table: "AspNetUsers",
                type: "timestamp with time zone",
                nullable: true);

            // One-time passwords that are already out get the full month from now, not an end in the past.
            migrationBuilder.Sql("""UPDATE "AspNetUsers" SET "TemporaryPasswordSetAtUtc" = now() WHERE "MustChangePassword" = TRUE;""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TemporaryPasswordSetAtUtc",
                table: "AspNetUsers");
        }
    }
}
