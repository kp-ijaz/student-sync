using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StudentSync.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FamilyRequestOpenOnce : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_FamilyRequests_TenantId_StudentId_Kind_TeacherId",
                table: "FamilyRequests",
                columns: new[] { "TenantId", "StudentId", "Kind", "TeacherId" },
                unique: true,
                filter: "\"Status\" = 'Open'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_FamilyRequests_TenantId_StudentId_Kind_TeacherId",
                table: "FamilyRequests");
        }
    }
}
