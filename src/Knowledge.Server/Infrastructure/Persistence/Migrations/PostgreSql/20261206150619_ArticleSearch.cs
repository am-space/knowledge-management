using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Knowledge.Server.Infrastructure.Persistence.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class ArticleSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE "ArticleSearch" (
                    "NodeId" uuid PRIMARY KEY REFERENCES "KnowledgeNodes" ("Id") ON DELETE CASCADE,
                    "WorkspaceId" uuid NOT NULL,
                    "RevisionId" uuid NOT NULL,
                    "Document" tsvector NOT NULL,
                    "OverflowTerms" text[]
                );

                CREATE FUNCTION "ArticleSearch_Document"(
                    title text, markdown text, OUT "Document" tsvector, OUT "OverflowTerms" text[])
                LANGUAGE plpgsql STRICT AS $$
                DECLARE
                    title_document tsvector := setweight(to_tsvector('pg_catalog.simple', title), 'A');
                BEGIN
                    "Document" := title_document || setweight(to_tsvector('pg_catalog.simple', markdown), 'D');
                EXCEPTION WHEN program_limit_exceeded THEN
                    -- Keep unusually large revisions searchable without imposing the vector size limit on saves.
                    "Document" := title_document;
                    "OverflowTerms" := ARRAY(
                        SELECT unnest(tsvector_to_array(title_document))
                        UNION
                        SELECT unnest(lexemes) FROM ts_debug('pg_catalog.simple', markdown)
                    );
                END;
                $$;

                INSERT INTO "ArticleSearch" ("NodeId", "WorkspaceId", "RevisionId", "Document", "OverflowTerms")
                SELECT n."Id", n."WorkspaceId", r."Id", search."Document", search."OverflowTerms"
                FROM "KnowledgeNodes" AS n
                JOIN "KnowledgeRevisions" AS r
                  ON r."WorkspaceId" = n."WorkspaceId" AND r."NodeId" = n."Id"
                 AND r."Id" = n."CurrentRevisionId"
                CROSS JOIN LATERAL "ArticleSearch_Document"(r."Title", r."ContentMarkdown") AS search
                WHERE n."Type" = 'Article';

                CREATE INDEX "IX_ArticleSearch_Document" ON "ArticleSearch" USING gin ("Document");
                CREATE INDEX "IX_ArticleSearch_OverflowTerms" ON "ArticleSearch" USING gin ("OverflowTerms")
                    WHERE "OverflowTerms" IS NOT NULL;
                CREATE INDEX "IX_ArticleSearch_WorkspaceId" ON "ArticleSearch" ("WorkspaceId");

                CREATE FUNCTION "ArticleSearch_Sync"() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."Type" <> 'Article' OR NEW."CurrentRevisionId" IS NULL THEN
                        DELETE FROM "ArticleSearch" WHERE "NodeId" = NEW."Id";
                    ELSE
                        INSERT INTO "ArticleSearch" ("NodeId", "WorkspaceId", "RevisionId", "Document", "OverflowTerms")
                        SELECT NEW."Id", NEW."WorkspaceId", r."Id", search."Document", search."OverflowTerms"
                        FROM "KnowledgeRevisions" AS r
                        CROSS JOIN LATERAL "ArticleSearch_Document"(r."Title", r."ContentMarkdown") AS search
                        WHERE r."WorkspaceId" = NEW."WorkspaceId" AND r."NodeId" = NEW."Id"
                          AND r."Id" = NEW."CurrentRevisionId"
                        ON CONFLICT ("NodeId") DO UPDATE SET
                            "WorkspaceId" = EXCLUDED."WorkspaceId",
                            "RevisionId" = EXCLUDED."RevisionId",
                            "Document" = EXCLUDED."Document",
                            "OverflowTerms" = EXCLUDED."OverflowTerms";
                    END IF;
                    RETURN NEW;
                END;
                $$;

                CREATE TRIGGER "ArticleSearch_Sync" AFTER INSERT OR UPDATE OF "CurrentRevisionId", "Type"
                    ON "KnowledgeNodes" FOR EACH ROW EXECUTE FUNCTION "ArticleSearch_Sync"();
                """);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER "ArticleSearch_Sync" ON "KnowledgeNodes";
                DROP FUNCTION "ArticleSearch_Sync"();
                DROP FUNCTION "ArticleSearch_Document"(text, text);
                DROP TABLE "ArticleSearch";
                """);

        }
    }
}
