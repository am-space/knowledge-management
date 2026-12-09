using Knowledge.Server.Knowledge.Features;
using Microsoft.EntityFrameworkCore;

namespace Knowledge.Server.Infrastructure.Persistence;

internal static class ArticleRelationQueries
{
    public static async Task<bool> WouldCreateCycleAsync(
        KnowledgeDbContext dbContext, Guid workspaceId, string type, Guid sourceId, Guid targetId,
        CancellationToken cancellationToken)
    {
        // Walk from the proposed target. UNION visits each reachable ID only once.
        // Archived endpoints keep their live edges in this traversal.
        const string sql = """
            WITH RECURSIVE reachable("Id") AS (
                SELECT n."Id" FROM "KnowledgeNodes" AS n
                WHERE n."WorkspaceId" = {0} AND n."Id" = {2}
                UNION
                SELECT r."TargetNodeId" FROM reachable
                JOIN "KnowledgeRelations" AS r ON r."SourceNodeId" = reachable."Id"
                WHERE r."WorkspaceId" = {0} AND r."Type" = {1} AND r."RemovedAt" IS NULL
            )
            SELECT EXISTS (SELECT 1 FROM reachable WHERE "Id" = {3}) AS "Value"
            """;
        var result = await dbContext.Database.SqlQueryRaw<bool>(sql, workspaceId, type, targetId, sourceId)
            .ToListAsync(cancellationToken);
        return result.Single();
    }

    public static async Task<List<ArticleRelationRow>?> ReadPageAsync(
        KnowledgeDbContext dbContext, Guid workspaceId, Guid articleId, int take,
        DateTimeOffset? afterCreatedAt, Guid? afterId, CancellationToken cancellationToken)
    {
        // Read selection and visibility in the same statement so an empty page can be
        // distinguished from a hidden subject even during an archive or restore.
        var activePath = ArticleHierarchyQueries.ActivePath(dbContext);
        var sql = $$"""
            WITH subject AS (
                SELECT n."Id" FROM "KnowledgeNodes" AS n
                WHERE n."WorkspaceId" = {0} AND n."Id" = {1} AND {{activePath}}
            ),
            adjacent AS (
                SELECT r.*, r."TargetNodeId" AS "OtherNodeId"
                FROM "KnowledgeRelations" AS r
                WHERE r."WorkspaceId" = {0} AND r."SourceNodeId" = {1} AND r."RemovedAt" IS NULL
                  AND (r."CreatedAt", r."Id") > ({2}, {3})
                UNION ALL
                SELECT r.*, r."SourceNodeId" AS "OtherNodeId"
                FROM "KnowledgeRelations" AS r
                WHERE r."WorkspaceId" = {0} AND r."TargetNodeId" = {1} AND r."RemovedAt" IS NULL
                  AND (r."CreatedAt", r."Id") > ({2}, {3})
            ),
            page AS (
                SELECT r."Id", r."SourceNodeId", r."TargetNodeId", r."Type", r."CreatedAt", r."CreatedBy",
                       r."OtherNodeId", n."CurrentRevisionId"
                FROM adjacent AS r
                JOIN "KnowledgeNodes" AS n ON n."WorkspaceId" = r."WorkspaceId" AND n."Id" = r."OtherNodeId"
                WHERE EXISTS (SELECT 1 FROM subject) AND {{activePath}}
                ORDER BY r."CreatedAt", r."Id"
                LIMIT {4}
            )
            SELECT page."Id", page."SourceNodeId", page."TargetNodeId", page."Type", page."CreatedAt", page."CreatedBy",
                   page."OtherNodeId", revision."Title" AS "OtherTitle"
            FROM subject LEFT JOIN page ON TRUE
            LEFT JOIN "KnowledgeRevisions" AS revision ON revision."WorkspaceId" = {0}
                AND revision."NodeId" = page."OtherNodeId" AND revision."Id" = page."CurrentRevisionId"
            ORDER BY page."CreatedAt", page."Id"
            """;
        var rows = await dbContext.Database.SqlQueryRaw<ListRow>(sql, workspaceId, articleId,
            afterCreatedAt ?? DateTimeOffset.MinValue, afterId ?? Guid.Empty, take).ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return null;
        }

        return rows.Where(row => row.Id.HasValue).Select(row => new ArticleRelationRow(
            new ArticleRelation(
                row.Id!.Value, workspaceId, row.SourceNodeId!.Value, row.TargetNodeId!.Value, row.Type!,
                ArticleRelation.DirectionFrom(row.Type!, row.SourceNodeId.Value, articleId),
                row.CreatedAt!.Value, row.CreatedBy!.Value),
            new ArticleRelationNeighbor(row.OtherNodeId!.Value, row.OtherTitle!))).ToList();
    }

    internal sealed record ArticleRelationRow(ArticleRelation Relation, ArticleRelationNeighbor Neighbor);

    private sealed record ListRow(Guid? Id, Guid? SourceNodeId, Guid? TargetNodeId, string? Type,
        DateTimeOffset? CreatedAt, Guid? CreatedBy, Guid? OtherNodeId, string? OtherTitle);
}
