using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StudentSync.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AdmissionTests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AdmissionOnly",
                table: "Questions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AlterColumn<Guid>(
                name: "TeacherId",
                table: "Exams",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "AdmissionPaperId",
                table: "Exams",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AdmissionPapers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Instructions = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: true),
                    GradeLevelId = table.Column<Guid>(type: "uuid", nullable: false),
                    CurriculumId = table.Column<Guid>(type: "uuid", nullable: true),
                    DurationMinutes = table.Column<int>(type: "integer", nullable: false),
                    IsArchived = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdmissionPapers", x => x.Id);
                    table.CheckConstraint("CK_AdmissionPapers_Duration", "\"DurationMinutes\" BETWEEN 1 AND 600");
                    table.ForeignKey(
                        name: "FK_AdmissionPapers_Curricula_CurriculumId",
                        column: x => x.CurriculumId,
                        principalTable: "Curricula",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdmissionPapers_GradeLevels_GradeLevelId",
                        column: x => x.GradeLevelId,
                        principalTable: "GradeLevels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdmissionPapers_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AdmissionPaperQuestions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PaperId = table.Column<Guid>(type: "uuid", nullable: false),
                    QuestionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    Marks = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdmissionPaperQuestions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AdmissionPaperQuestions_AdmissionPapers_PaperId",
                        column: x => x.PaperId,
                        principalTable: "AdmissionPapers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AdmissionPaperQuestions_Questions_QuestionId",
                        column: x => x.QuestionId,
                        principalTable: "Questions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdmissionPaperQuestions_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Exams_AdmissionPaperId",
                table: "Exams",
                column: "AdmissionPaperId");

            migrationBuilder.CreateIndex(
                name: "IX_AdmissionPaperQuestions_PaperId_QuestionId",
                table: "AdmissionPaperQuestions",
                columns: new[] { "PaperId", "QuestionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AdmissionPaperQuestions_QuestionId",
                table: "AdmissionPaperQuestions",
                column: "QuestionId");

            migrationBuilder.CreateIndex(
                name: "IX_AdmissionPaperQuestions_TenantId",
                table: "AdmissionPaperQuestions",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_AdmissionPapers_CurriculumId",
                table: "AdmissionPapers",
                column: "CurriculumId");

            migrationBuilder.CreateIndex(
                name: "IX_AdmissionPapers_GradeLevelId",
                table: "AdmissionPapers",
                column: "GradeLevelId");

            migrationBuilder.CreateIndex(
                name: "IX_AdmissionPapers_TenantId",
                table: "AdmissionPapers",
                column: "TenantId");

            migrationBuilder.AddForeignKey(
                name: "FK_Exams_AdmissionPapers_AdmissionPaperId",
                table: "Exams",
                column: "AdmissionPaperId",
                principalTable: "AdmissionPapers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Exams_AdmissionPapers_AdmissionPaperId",
                table: "Exams");

            migrationBuilder.DropTable(
                name: "AdmissionPaperQuestions");

            migrationBuilder.DropTable(
                name: "AdmissionPapers");

            migrationBuilder.DropIndex(
                name: "IX_Exams_AdmissionPaperId",
                table: "Exams");

            migrationBuilder.DropColumn(
                name: "AdmissionOnly",
                table: "Questions");

            migrationBuilder.DropColumn(
                name: "AdmissionPaperId",
                table: "Exams");

            migrationBuilder.AlterColumn<Guid>(
                name: "TeacherId",
                table: "Exams",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
