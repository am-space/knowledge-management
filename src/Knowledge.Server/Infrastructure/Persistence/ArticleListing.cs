using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Knowledge.Features;
using Microsoft.EntityFrameworkCore;

namespace Knowledge.Server.Infrastructure.Persistence;

internal static class ArticleListing
{
    public static async Task<List<ArticleSummary>?> ReadAsync(
        KnowledgeDbContext dbContext,
        Guid workspaceId,
        Guid? parentId,
        int take,
        DateTimeOffset? afterCreatedAt,
        Guid? afterId,
        bool includeArchived,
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
            includeArchived,
        ];
        if (parentId is Guid parent)
        {
            parameters = [.. parameters, parent];
        }

        // SQLite compares the stored UTC timestamp and UUID text directly. PostgreSQL uses
        // native timestamp and UUID ordering, which gives the same order for these values.
        // Use an exact parent predicate and seek so both providers can use the listing index.
        var activePath = ArticleHierarchyQueries.ActivePath(dbContext);
        var parentPredicate = parentId is null ? """n."ParentId" IS NULL""" : """n."ParentId" = {7}""";
        var selection = parentId is null ? "SELECT 1" : $$"""
            SELECT 1 FROM "KnowledgeNodes" AS n
            WHERE n."WorkspaceId" = {0} AND n."Id" = {7} AND n."Type" = {1}
              AND n."CurrentRevisionId" IS NOT NULL AND ({6} OR {{activePath}})
            """;

        // The selection row distinguishes an empty branch from an unavailable parent in
        // the same statement that reads the page, including during an archive or restore.
        var sql = $$"""
            WITH selection AS ({{selection}}),
            page AS (
                SELECT n."Id", n."WorkspaceId", n."ParentId", r."Title", n."CreatedAt",
                       r."Id" AS "CurrentRevisionId", r."Version" AS "CurrentRevisionVersion",
                       lower(n."Status") AS "Status", n."StructureVersion",
                       CASE WHEN {6} AND NOT {{activePath}}
                            THEN 'archived' ELSE 'active' END AS "EffectiveStatus",
                       EXISTS (
                           SELECT 1 FROM "KnowledgeNodes" AS child
                           WHERE child."WorkspaceId" = {0}
                             AND child."ParentId" = n."Id"
                             AND child."Type" = {1} AND ({6} OR child."Status" = {2})
                             AND child."CurrentRevisionId" IS NOT NULL
                       ) AS "HasChildren"
                FROM "KnowledgeNodes" AS n
                JOIN "KnowledgeRevisions" AS r
                  ON r."WorkspaceId" = n."WorkspaceId" AND r."NodeId" = n."Id"
                 AND r."Id" = n."CurrentRevisionId"
                WHERE n."WorkspaceId" = {0}
                  AND {{parentPredicate}}
                  AND n."Type" = {1} AND ({6} OR n."Status" = {2})
                  AND (n."CreatedAt", n."Id") > ({3}, {4})
                  AND EXISTS (SELECT 1 FROM selection)
                ORDER BY n."CreatedAt", n."Id"
                LIMIT {5}
            )
            SELECT page.* FROM selection LEFT JOIN page ON TRUE
            ORDER BY page."CreatedAt", page."Id"
            """;
        var rows = await dbContext.Database.SqlQueryRaw<ListRow>(sql, parameters).ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return null;
        }

        return rows.Where(row => row.Id.HasValue).Select(row => new ArticleSummary(
            row.Id!.Value, row.WorkspaceId!.Value, row.ParentId, row.Title!, row.CreatedAt!.Value,
            row.CurrentRevisionId!.Value, row.CurrentRevisionVersion!.Value, row.HasChildren!.Value)
        {
            Status = row.Status!,
            EffectiveStatus = row.EffectiveStatus!,
            StructureVersion = row.StructureVersion!.Value,
        }).ToList();
    }

    private sealed record ListRow(
        Guid? Id,
        Guid? WorkspaceId,
        Guid? ParentId,
        string? Title,
        DateTimeOffset? CreatedAt,
        Guid? CurrentRevisionId,
        int? CurrentRevisionVersion,
        bool? HasChildren,
        string? Status,
        string? EffectiveStatus,
        int? StructureVersion);
}
