using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StudentSync.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FamilyPortal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Parents sign in again from this release (owner decision 2026-12-29). An account created before parent
            // sign-in was switched off must not start working by itself: every existing parent account is switched off
            // here, and the admin switches on the ones that should work (People ▸ Parents). Nothing is deleted.
            migrationBuilder.Sql("UPDATE \"AspNetUsers\" SET \"IsActive\" = false WHERE \"Role\" = 'Parent';");

            migrationBuilder.AddColumn<Guid>(
                name: "MentorTeacherId",
                table: "Students",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PreferredTime",
                table: "Leads",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ChapterId",
                table: "ClassReports",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "QuickCheckOutOf",
                table: "ClassReports",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "QuickCheckScore",
                table: "ClassReports",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "WeeklySummarySms",
                table: "AutomationSettings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "FamilyRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    StudentId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    TeacherId = table.Column<Guid>(type: "uuid", nullable: false),
                    Note = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: false),
                    PreferredTime = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Answer = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: true),
                    MeetingAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AnsweredByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    AnsweredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FamilyRequests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FamilyRequests_AspNetUsers_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FamilyRequests_Students_StudentId",
                        column: x => x.StudentId,
                        principalTable: "Students",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FamilyRequests_Teachers_TeacherId",
                        column: x => x.TeacherId,
                        principalTable: "Teachers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FamilyRequests_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TeacherFeedback",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    StudentId = table.Column<Guid>(type: "uuid", nullable: false),
                    TeacherId = table.Column<Guid>(type: "uuid", nullable: false),
                    ByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Month = table.Column<DateOnly>(type: "date", nullable: false),
                    Rating = table.Column<int>(type: "integer", nullable: false),
                    Comment = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeacherFeedback", x => x.Id);
                    table.CheckConstraint("CK_TeacherFeedback_Rating", "\"Rating\" BETWEEN 1 AND 5");
                    table.ForeignKey(
                        name: "FK_TeacherFeedback_AspNetUsers_ByUserId",
                        column: x => x.ByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TeacherFeedback_Students_StudentId",
                        column: x => x.StudentId,
                        principalTable: "Students",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TeacherFeedback_Teachers_TeacherId",
                        column: x => x.TeacherId,
                        principalTable: "Teachers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TeacherFeedback_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Students_MentorTeacherId",
                table: "Students",
                column: "MentorTeacherId");

            migrationBuilder.CreateIndex(
                name: "IX_ClassReports_ChapterId",
                table: "ClassReports",
                column: "ChapterId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ClassReports_QuickCheck",
                table: "ClassReports",
                sql: "(\"QuickCheckScore\" IS NULL AND \"QuickCheckOutOf\" IS NULL) OR (\"QuickCheckOutOf\" BETWEEN 1 AND 100 AND \"QuickCheckScore\" BETWEEN 0 AND \"QuickCheckOutOf\")");

            migrationBuilder.CreateIndex(
                name: "IX_FamilyRequests_RequestedByUserId",
                table: "FamilyRequests",
                column: "RequestedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_FamilyRequests_StudentId",
                table: "FamilyRequests",
                column: "StudentId");

            migrationBuilder.CreateIndex(
                name: "IX_FamilyRequests_TeacherId",
                table: "FamilyRequests",
                column: "TeacherId");

            migrationBuilder.CreateIndex(
                name: "IX_FamilyRequests_TenantId",
                table: "FamilyRequests",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_FamilyRequests_TenantId_Status_CreatedAtUtc",
                table: "FamilyRequests",
                columns: new[] { "TenantId", "Status", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_TeacherFeedback_ByUserId",
                table: "TeacherFeedback",
                column: "ByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_TeacherFeedback_StudentId",
                table: "TeacherFeedback",
                column: "StudentId");

            migrationBuilder.CreateIndex(
                name: "IX_TeacherFeedback_TeacherId_Month",
                table: "TeacherFeedback",
                columns: new[] { "TeacherId", "Month" });

            migrationBuilder.CreateIndex(
                name: "IX_TeacherFeedback_TenantId",
                table: "TeacherFeedback",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_TeacherFeedback_TenantId_StudentId_TeacherId_ByUserId_Month",
                table: "TeacherFeedback",
                columns: new[] { "TenantId", "StudentId", "TeacherId", "ByUserId", "Month" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ClassReports_Chapters_ChapterId",
                table: "ClassReports",
                column: "ChapterId",
                principalTable: "Chapters",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_Students_Teachers_MentorTeacherId",
                table: "Students",
                column: "MentorTeacherId",
                principalTable: "Teachers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ClassReports_Chapters_ChapterId",
                table: "ClassReports");

            migrationBuilder.DropForeignKey(
                name: "FK_Students_Teachers_MentorTeacherId",
                table: "Students");

            migrationBuilder.DropTable(
                name: "FamilyRequests");

            migrationBuilder.DropTable(
                name: "TeacherFeedback");

            migrationBuilder.DropIndex(
                name: "IX_Students_MentorTeacherId",
                table: "Students");

            migrationBuilder.DropIndex(
                name: "IX_ClassReports_ChapterId",
                table: "ClassReports");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ClassReports_QuickCheck",
                table: "ClassReports");

            migrationBuilder.DropColumn(
                name: "MentorTeacherId",
                table: "Students");

            migrationBuilder.DropColumn(
                name: "PreferredTime",
                table: "Leads");

            migrationBuilder.DropColumn(
                name: "ChapterId",
                table: "ClassReports");

            migrationBuilder.DropColumn(
                name: "QuickCheckOutOf",
                table: "ClassReports");

            migrationBuilder.DropColumn(
                name: "QuickCheckScore",
                table: "ClassReports");

            migrationBuilder.DropColumn(
                name: "WeeklySummarySms",
                table: "AutomationSettings");
        }
    }
}
