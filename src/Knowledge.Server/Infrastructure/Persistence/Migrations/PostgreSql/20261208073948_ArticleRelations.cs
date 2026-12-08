using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Knowledge.Server.Infrastructure.Persistence.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class ArticleRelations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "KnowledgeRelations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceNodeId = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetNodeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    RemovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RemovedBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KnowledgeRelations", x => x.Id);
                    table.CheckConstraint("CK_KnowledgeRelations_DistinctEndpoints", "\"SourceNodeId\" <> \"TargetNodeId\"");
                    table.CheckConstraint("CK_KnowledgeRelations_RemovalProvenance", "(\"RemovedAt\" IS NULL) = (\"RemovedBy\" IS NULL)");
                    table.CheckConstraint("CK_KnowledgeRelations_SupportedType", "\"Type\" IN ('relates_to', 'depends_on', 'supersedes')");
                    table.CheckConstraint("CK_KnowledgeRelations_SymmetricOrder", "\"Type\" <> 'relates_to' OR \"SourceNodeId\" < \"TargetNodeId\"");
                    table.ForeignKey(
                        name: "FK_KnowledgeRelations_KnowledgeNodes_WorkspaceId_SourceNodeId",
                        columns: x => new { x.WorkspaceId, x.SourceNodeId },
                        principalTable: "KnowledgeNodes",
                        principalColumns: new[] { "WorkspaceId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KnowledgeRelations_KnowledgeNodes_WorkspaceId_TargetNodeId",
                        columns: x => new { x.WorkspaceId, x.TargetNodeId },
                        principalTable: "KnowledgeNodes",
                        principalColumns: new[] { "WorkspaceId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KnowledgeRelations_Users_CreatedBy",
                        column: x => x.CreatedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KnowledgeRelations_Users_RemovedBy",
                        column: x => x.RemovedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeRelations_CreatedBy",
                table: "KnowledgeRelations",
                column: "CreatedBy");

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeRelations_RemovedBy",
                table: "KnowledgeRelations",
                column: "RemovedBy");

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeRelations_WorkspaceId_SourceNodeId_CreatedAt_Id",
                table: "KnowledgeRelations",
                columns: new[] { "WorkspaceId", "SourceNodeId", "CreatedAt", "Id" },
                filter: "\"RemovedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeRelations_WorkspaceId_SourceNodeId_Type_TargetNode~",
                table: "KnowledgeRelations",
                columns: new[] { "WorkspaceId", "SourceNodeId", "Type", "TargetNodeId" },
                unique: true,
                filter: "\"RemovedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeRelations_WorkspaceId_TargetNodeId_CreatedAt_Id",
                table: "KnowledgeRelations",
                columns: new[] { "WorkspaceId", "TargetNodeId", "CreatedAt", "Id" },
                filter: "\"RemovedAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "KnowledgeRelations");
        }
    }
}
