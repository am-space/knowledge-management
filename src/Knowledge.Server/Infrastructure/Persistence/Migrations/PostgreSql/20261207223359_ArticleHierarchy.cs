using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Knowledge.Server.Infrastructure.Persistence.Migrations.PostgreSql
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
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StructureVersion",
                table: "KnowledgeNodes",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            // Preserve each Article's original parent before the move endpoint can change it.
            migrationBuilder.Sql("""
                UPDATE "KnowledgeNodes" SET "InitialParentId" = "ParentId" WHERE "ParentId" IS NOT NULL;
                """);

            migrationBuilder.CreateTable(
                name: "ArticleStructureChanges",
                columns: table => new
                {
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    NodeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    PreviousVersion = table.Column<int>(type: "integer", nullable: false),
                    Operation = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    PreviousParentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ParentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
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
                        name: "FK_ArticleStructureChanges_KnowledgeNodes_WorkspaceId_Previous~",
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

            migrationBuilder.AddCheckConstraint(
                name: "CK_KnowledgeNodes_StructureVersionIsPositive",
                table: "KnowledgeNodes",
                sql: "\"StructureVersion\" >= 1");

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

            migrationBuilder.DropCheckConstraint(
                name: "CK_KnowledgeNodes_StructureVersionIsPositive",
                table: "KnowledgeNodes");

            migrationBuilder.DropColumn(
                name: "InitialParentId",
                table: "KnowledgeNodes");

            migrationBuilder.DropColumn(
                name: "StructureVersion",
                table: "KnowledgeNodes");
        }
    }
}
