using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Knowledge.Server.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class ArticleHierarchy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "InitialParentId",
                table: "KnowledgeNodes",
                type: "TEXT",
                nullable: true);

            // Add the check with the column so SQLite can preserve the search triggers on the table.
            migrationBuilder.Sql("""
                ALTER TABLE "KnowledgeNodes" ADD COLUMN "StructureVersion" INTEGER NOT NULL DEFAULT 1
                    CONSTRAINT "CK_KnowledgeNodes_StructureVersionIsPositive" CHECK ("StructureVersion" >= 1);
                """);

            // Preserve each Article's original parent before the move endpoint can change it.
            migrationBuilder.Sql("""
                UPDATE "KnowledgeNodes" SET "InitialParentId" = "ParentId" WHERE "ParentId" IS NOT NULL;
                """);

            migrationBuilder.CreateTable(
                name: "ArticleStructureChanges",
                columns: table => new
                {
                    WorkspaceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    NodeId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    PreviousVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    Operation = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    PreviousParentId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ParentId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ActorId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArticleStructureChanges", x => new { x.WorkspaceId, x.NodeId, x.Version });
                    table.CheckConstraint("CK_ArticleStructureChanges_VersionSequence", "\"PreviousVersion\" >= 1 AND \"Version\" = \"PreviousVersion\" + 1");
                    table.ForeignKey(
                        name: "FK_ArticleStructureChanges_KnowledgeNodes_WorkspaceId_NodeId",
                        columns: x => new { x.WorkspaceId, x.NodeId },
                        principalTable: "KnowledgeNodes",
                        principalColumns: new[] { "WorkspaceId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ArticleStructureChanges_KnowledgeNodes_WorkspaceId_ParentId",
                        columns: x => new { x.WorkspaceId, x.ParentId },
                        principalTable: "KnowledgeNodes",
                        principalColumns: new[] { "WorkspaceId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ArticleStructureChanges_KnowledgeNodes_WorkspaceId_PreviousParentId",
                        columns: x => new { x.WorkspaceId, x.PreviousParentId },
                        principalTable: "KnowledgeNodes",
                        principalColumns: new[] { "WorkspaceId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ArticleStructureChanges_Users_ActorId",
                        column: x => x.ActorId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ArticleStructureChanges_ActorId",
                table: "ArticleStructureChanges",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_ArticleStructureChanges_WorkspaceId_ParentId",
                table: "ArticleStructureChanges",
                columns: new[] { "WorkspaceId", "ParentId" });

            migrationBuilder.CreateIndex(
                name: "IX_ArticleStructureChanges_WorkspaceId_PreviousParentId",
                table: "ArticleStructureChanges",
                columns: new[] { "WorkspaceId", "PreviousParentId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ArticleStructureChanges");

            migrationBuilder.Sql("""
                ALTER TABLE "KnowledgeNodes" DROP COLUMN "StructureVersion";
                ALTER TABLE "KnowledgeNodes" DROP COLUMN "InitialParentId";
                """);
        }
    }
}
