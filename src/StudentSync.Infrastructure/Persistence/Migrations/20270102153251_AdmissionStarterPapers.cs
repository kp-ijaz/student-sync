using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StudentSync.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AdmissionStarterPapers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BuiltInKey",
                table: "AdmissionPapers",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AdmissionPapers_TenantId_BuiltInKey",
                table: "AdmissionPapers",
                columns: new[] { "TenantId", "BuiltInKey" },
                unique: true,
                filter: "\"BuiltInKey\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AdmissionPapers_TenantId_BuiltInKey",
                table: "AdmissionPapers");

            migrationBuilder.DropColumn(
                name: "BuiltInKey",
                table: "AdmissionPapers");
        }
    }
}
