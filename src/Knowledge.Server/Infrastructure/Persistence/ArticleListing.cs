using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Knowledge.Features;
using Microsoft.EntityFrameworkCore;

namespace Knowledge.Server.Infrastructure.Persistence;

internal static class ArticleListing
{
    public static Task<List<ArticleSummary>> ReadAsync(
        KnowledgeDbContext dbContext,
        Guid workspaceId,
        Guid? parentId,
        int take,
        DateTimeOffset? afterCreatedAt,
        Guid? afterId,
        CancellationToken cancellationToken)
    {
        // The first page starts before every valid ordering key. Node IDs cannot be empty.
        object[] parameters =
        [
            workspaceId,
            nameof(KnowledgeNodeType.Article),
            nameof(KnowledgeNodeStatus.Active),
            afterCreatedAt ?? DateTimeOffset.MinValue,
            afterId ?? Guid.Empty,
            take,
        ];
        if (parentId is Guid parent)
        {
            parameters = [.. parameters, parent];
        }

        // SQLite compares the stored UTC timestamp and UUID text directly. PostgreSQL uses
        // native timestamp and UUID ordering, which gives the same order for these values.
        // Use an exact parent predicate and seek so both providers can use the listing index.
        // The only SQL fragment selected at runtime is one of these two fixed predicates.
        var parentPredicate = parentId is null ? """n."ParentId" IS NULL""" : """n."ParentId" = {6}""";
        var sql = $$"""
            SELECT n."Id", n."WorkspaceId", n."ParentId", r."Title", n."CreatedAt",
                   r."Id" AS "CurrentRevisionId", r."Version" AS "CurrentRevisionVersion",
                   EXISTS (
                       SELECT 1 FROM "KnowledgeNodes" AS child
                       WHERE child."WorkspaceId" = {0}
                         AND child."ParentId" = n."Id"
                         AND child."Type" = {1} AND child."Status" = {2}
                         AND child."CurrentRevisionId" IS NOT NULL
                   ) AS "HasChildren"
            FROM "KnowledgeNodes" AS n
            JOIN "KnowledgeRevisions" AS r
              ON r."WorkspaceId" = n."WorkspaceId" AND r."NodeId" = n."Id"
             AND r."Id" = n."CurrentRevisionId"
            WHERE n."WorkspaceId" = {0}
              AND {{parentPredicate}}
              AND n."Type" = {1} AND n."Status" = {2}
              AND (n."CreatedAt", n."Id") > ({3}, {4})
            ORDER BY n."CreatedAt", n."Id"
            LIMIT {5}
            """;
        return dbContext.Database.SqlQueryRaw<ArticleSummary>(sql, parameters).ToListAsync(cancellationToken);
    }
}
