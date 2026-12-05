using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Knowledge.Server.Infrastructure.Persistence.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class ArticleNavigationIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_KnowledgeNodes_WorkspaceId_ParentId",
                table: "KnowledgeNodes");

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeNodes_WorkspaceId_ParentId_CreatedAt_Id",
                table: "KnowledgeNodes",
                columns: new[] { "WorkspaceId", "ParentId", "CreatedAt", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_KnowledgeNodes_WorkspaceId_ParentId_CreatedAt_Id",
                table: "KnowledgeNodes");

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeNodes_WorkspaceId_ParentId",
                table: "KnowledgeNodes",
                columns: new[] { "WorkspaceId", "ParentId" });
        }
    }
}
