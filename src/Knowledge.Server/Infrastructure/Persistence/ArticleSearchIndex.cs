using Microsoft.EntityFrameworkCore;

namespace Knowledge.Server.Infrastructure.Persistence;

internal static class ArticleSearchIndex
{
    private const int MaximumExcerptLength = 320;

    public static Task<List<Match>> ReadAsync(
        KnowledgeDbContext dbContext,
        Guid workspaceId,
        string[] terms,
        int take,
        int afterRank,
        Guid afterId,
        CancellationToken cancellationToken)
    {
        var activePath = ArticleHierarchyQueries.ActivePath(dbContext);
        if (dbContext.Database.IsSqlite())
        {
            var scope = $"""WorkspaceId : "{workspaceId:D}" AND """;
            var keywords = string.Join(" AND ", terms.Select(term => $"\"{term}\""));
            var sqlite = $$"""
                WITH title_matches AS (
                    SELECT rowid FROM "ArticleSearch"
                    WHERE "ArticleSearch" MATCH {0}
                )
                SELECT n."Id", n."WorkspaceId", r."Title", r."Id" AS "RevisionId", r."Version" AS "RevisionVersion",
                       substr(CASE WHEN title_matches.rowid IS NOT NULL THEN r."Title"
                                   ELSE snippet("ArticleSearch", 4, '', '', '…', 24)
                              END, 1, {1}) AS "Excerpt",
                       CASE WHEN title_matches.rowid IS NULL THEN 1 ELSE 0 END AS "Rank"
                FROM "ArticleSearch"
                JOIN "KnowledgeNodes" AS n ON n."Id" = "ArticleSearch"."NodeId"
                    AND n."WorkspaceId" = "ArticleSearch"."WorkspaceId"
                JOIN "KnowledgeRevisions" AS r ON r."WorkspaceId" = n."WorkspaceId" AND r."NodeId" = n."Id"
                    AND r."Id" = n."CurrentRevisionId" AND r."Id" = "ArticleSearch"."RevisionId"
                LEFT JOIN title_matches ON title_matches.rowid = "ArticleSearch".rowid
                WHERE "ArticleSearch" MATCH {2}
                    AND n."WorkspaceId" = {3} AND {{activePath}}
                    AND (CASE WHEN title_matches.rowid IS NULL THEN 1 ELSE 0 END, n."Id") > ({4}, {5})
                ORDER BY "Rank", n."Id"
                LIMIT {6}
                """;
            return dbContext.Database.SqlQueryRaw<Match>(
                sqlite, scope + "Title : (" + keywords + ")", MaximumExcerptLength,
                scope + "{Title ContentMarkdown} : (" + keywords + ")", workspaceId, afterRank, afterId, take)
                .ToListAsync(cancellationToken);
        }

        var postgreSql = $$"""
            WITH input AS (SELECT {0} AS terms),
            search_query AS (
                SELECT plainto_tsquery('pg_catalog.simple', terms) AS query,
                       tsvector_to_array(to_tsvector('pg_catalog.simple', terms)) AS lexemes
                FROM input
            ),
            excerpt_query AS (
                SELECT to_tsquery('pg_catalog.simple', string_agg(quote_literal(lexeme), ' | ')) AS query
                FROM search_query CROSS JOIN LATERAL unnest(lexemes) AS lexeme
            ),
            ranked AS (
                SELECT n."Id", n."WorkspaceId", s."RevisionId",
                       CASE WHEN ts_filter(s."Document", ARRAY['A']::"char"[]) @@ query THEN 0 ELSE 1 END AS "Rank"
                FROM "ArticleSearch" AS s
                JOIN "KnowledgeNodes" AS n ON n."WorkspaceId" = s."WorkspaceId" AND n."Id" = s."NodeId"
                    AND n."CurrentRevisionId" = s."RevisionId"
                CROSS JOIN search_query
                WHERE n."WorkspaceId" = {1} AND {{activePath}}
                    AND (s."Document" @@ query OR
                        (s."OverflowTerms" IS NOT NULL AND numnode(query) > 0 AND s."OverflowTerms" @> lexemes))
            ),
            page AS (
                SELECT * FROM ranked
                WHERE ("Rank", "Id") > ({2}, {3})
                ORDER BY "Rank", "Id"
                LIMIT {4}
            )
            SELECT page."Id", page."WorkspaceId", r."Title", r."Id" AS "RevisionId", r."Version" AS "RevisionVersion",
                   left(CASE WHEN page."Rank" = 0 THEN r."Title"
                             ELSE ts_headline('pg_catalog.simple', r."ContentMarkdown", query,
                                 'StartSel="", StopSel="", MaxWords=24, MinWords=8, MaxFragments=1')
                        END, {5}) AS "Excerpt",
                   page."Rank"
            FROM page
            JOIN "KnowledgeRevisions" AS r ON r."WorkspaceId" = page."WorkspaceId" AND r."NodeId" = page."Id"
                AND r."Id" = page."RevisionId"
            CROSS JOIN excerpt_query
            ORDER BY page."Rank", page."Id"
            """;
        return dbContext.Database.SqlQueryRaw<Match>(
            postgreSql, string.Join(' ', terms), workspaceId, afterRank, afterId, take, MaximumExcerptLength)
            .ToListAsync(cancellationToken);
    }

    internal sealed record Match(
        Guid Id, Guid WorkspaceId, string Title, Guid RevisionId, int RevisionVersion, string Excerpt, int Rank);
}
