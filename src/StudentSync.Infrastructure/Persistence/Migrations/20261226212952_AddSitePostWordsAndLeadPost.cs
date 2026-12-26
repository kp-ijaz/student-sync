using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StudentSync.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSitePostWordsAndLeadPost : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "WordCount",
                table: "SitePosts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Posts written before this column existed get their count now.
            migrationBuilder.Sql("""
                UPDATE "SitePosts" SET "WordCount" = COALESCE(array_length(regexp_split_to_array(btrim("Body"), '\s+'), 1), 0) WHERE btrim("Body") <> '';
                """);

            migrationBuilder.AddColumn<Guid>(
                name: "SitePostId",
                table: "Leads",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Leads_SitePostId",
                table: "Leads",
                column: "SitePostId");

            migrationBuilder.AddForeignKey(
                name: "FK_Leads_SitePosts_SitePostId",
                table: "Leads",
                column: "SitePostId",
                principalTable: "SitePosts",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Leads_SitePosts_SitePostId",
                table: "Leads");

            migrationBuilder.DropIndex(
                name: "IX_Leads_SitePostId",
                table: "Leads");

            migrationBuilder.DropColumn(
                name: "WordCount",
                table: "SitePosts");

            migrationBuilder.DropColumn(
                name: "SitePostId",
                table: "Leads");
        }
    }
}
