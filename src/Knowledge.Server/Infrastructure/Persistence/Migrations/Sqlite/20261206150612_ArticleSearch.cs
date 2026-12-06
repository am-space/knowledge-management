using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Knowledge.Server.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class ArticleSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE VIRTUAL TABLE "ArticleSearch" USING fts5(
                    WorkspaceId, NodeId, RevisionId UNINDEXED, Title, ContentMarkdown,
                    tokenize = 'unicode61'
                );

                INSERT INTO "ArticleSearch" ("WorkspaceId", "NodeId", "RevisionId", "Title", "ContentMarkdown")
                SELECT n."WorkspaceId", n."Id", r."Id", r."Title", r."ContentMarkdown"
                FROM "KnowledgeNodes" AS n
                JOIN "KnowledgeRevisions" AS r
                  ON r."WorkspaceId" = n."WorkspaceId" AND r."NodeId" = n."Id"
                 AND r."Id" = n."CurrentRevisionId"
                WHERE n."Type" = 'Article';

                CREATE TRIGGER "ArticleSearch_Insert" AFTER INSERT ON "KnowledgeNodes"
                WHEN new."Type" = 'Article' AND new."CurrentRevisionId" IS NOT NULL
                BEGIN
                    INSERT INTO "ArticleSearch" ("WorkspaceId", "NodeId", "RevisionId", "Title", "ContentMarkdown")
                    SELECT new."WorkspaceId", new."Id", r."Id", r."Title", r."ContentMarkdown"
                    FROM "KnowledgeRevisions" AS r
                    WHERE r."WorkspaceId" = new."WorkspaceId" AND r."NodeId" = new."Id"
                      AND r."Id" = new."CurrentRevisionId";
                END;

                CREATE TRIGGER "ArticleSearch_Update" AFTER UPDATE OF "CurrentRevisionId", "Type" ON "KnowledgeNodes"
                WHEN old."CurrentRevisionId" IS NOT new."CurrentRevisionId" OR old."Type" <> new."Type"
                BEGIN
                    DELETE FROM "ArticleSearch" WHERE "ArticleSearch" MATCH 'NodeId : "' || old."Id" || '"';
                    INSERT INTO "ArticleSearch" ("WorkspaceId", "NodeId", "RevisionId", "Title", "ContentMarkdown")
                    SELECT new."WorkspaceId", new."Id", r."Id", r."Title", r."ContentMarkdown"
                    FROM "KnowledgeRevisions" AS r
                    WHERE new."Type" = 'Article' AND r."WorkspaceId" = new."WorkspaceId" AND r."NodeId" = new."Id"
                      AND r."Id" = new."CurrentRevisionId";
                END;

                CREATE TRIGGER "ArticleSearch_Delete" AFTER DELETE ON "KnowledgeNodes"
                BEGIN
                    DELETE FROM "ArticleSearch" WHERE "ArticleSearch" MATCH 'NodeId : "' || old."Id" || '"';
                END;
                """);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER "ArticleSearch_Delete";
                DROP TRIGGER "ArticleSearch_Update";
                DROP TRIGGER "ArticleSearch_Insert";
                DROP TABLE "ArticleSearch";
                """);

        }
    }
}
