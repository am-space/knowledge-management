using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Knowledge.Features;
using Microsoft.EntityFrameworkCore;

namespace Knowledge.Server.Infrastructure.Persistence;

internal static class ArticleHierarchyQueries
{
    // SQLite keeps the left side of a CROSS JOIN outermost. Read the next ancestor
    // ID first so the parent lookup can seek on both workspace and ID.
    private static readonly string SqliteActivePath = BuildActivePath("CROSS JOIN");
    private static readonly string PostgreSqlActivePath = BuildActivePath("JOIN");

    internal static string ActivePath(KnowledgeDbContext dbContext) =>
        dbContext.Database.IsSqlite() ? SqliteActivePath : PostgreSqlActivePath;

    // The outer query supplies a workspace-scoped Article as n. A path is visible only
    // when it reaches a root through active Articles with committed revisions.
    private static string BuildActivePath(string join) => $$"""
        (n."Type" = 'Article' AND n."Status" = 'Active' AND n."CurrentRevisionId" IS NOT NULL AND EXISTS (
            WITH RECURSIVE next_ancestor("Id") AS (
                SELECT n."ParentId"
                UNION
                SELECT parent."ParentId"
                FROM next_ancestor
                {{join}} "KnowledgeNodes" AS parent
                  ON parent."WorkspaceId" = n."WorkspaceId" AND parent."Id" = next_ancestor."Id"
                WHERE parent."Type" = 'Article' AND parent."Status" = 'Active'
                  AND parent."CurrentRevisionId" IS NOT NULL
            )
            SELECT 1 FROM next_ancestor WHERE "Id" IS NULL
        ))
        """;

    public static IQueryable<KnowledgeNode> ActiveArticle(KnowledgeDbContext dbContext, Guid workspaceId, Guid nodeId)
    {
        var sql = $$"""
            SELECT n.* FROM "KnowledgeNodes" AS n
            WHERE n."WorkspaceId" = {0} AND n."Id" = {1} AND {{ActivePath(dbContext)}}
            """;
        return dbContext.KnowledgeNodes.FromSqlRaw(sql, workspaceId, nodeId);
    }

    public static Task<ArticleRecoveryState?> ReadRecoveryStateAsync(
        KnowledgeDbContext dbContext, Guid workspaceId, Guid nodeId, CancellationToken cancellationToken)
    {
        var sql = $$"""
            SELECT n."Id", n."WorkspaceId", n."ParentId", lower(n."Status") AS "Status", n."StructureVersion",
                   CASE WHEN {{ActivePath(dbContext)}} THEN 'active' ELSE 'archived' END AS "EffectiveStatus"
            FROM "KnowledgeNodes" AS n
            WHERE n."WorkspaceId" = {0} AND n."Id" = {1} AND n."Type" = 'Article'
              AND n."CurrentRevisionId" IS NOT NULL
            """;
        return dbContext.Database.SqlQueryRaw<ArticleRecoveryState>(sql, workspaceId, nodeId)
            .SingleOrDefaultAsync(cancellationToken);
    }

    // UNION visits each node only once, including if stored data contains a cycle.
    private const string Lineage = """
        WITH RECURSIVE lineage AS (
            SELECT "Id", "ParentId", "Status"
            FROM "KnowledgeNodes"
            WHERE "WorkspaceId" = {0} AND "Id" = {1} AND "Type" = {2}
              AND "CurrentRevisionId" IS NOT NULL
            UNION
            SELECT parent."Id", parent."ParentId", parent."Status"
            FROM lineage AS child
            JOIN "KnowledgeNodes" AS parent ON parent."Id" = child."ParentId"
            WHERE parent."WorkspaceId" = {0} AND parent."Type" = {2}
              AND parent."CurrentRevisionId" IS NOT NULL
        )
        """;

    public static async Task<PathState> InspectAsync(
        KnowledgeDbContext dbContext,
        Guid workspaceId,
        Guid nodeId,
        Guid movedNodeId,
        CancellationToken cancellationToken)
    {
        const string sql = Lineage + """

            SELECT EXISTS (SELECT 1 FROM lineage WHERE "ParentId" IS NULL) AS "ReachesRoot",
                   NOT EXISTS (SELECT 1 FROM lineage WHERE "Status" <> {3}) AS "IsActive",
                   EXISTS (SELECT 1 FROM lineage WHERE "Id" = {4}) AS "ContainsMovedNode"
            """;

        var results = await dbContext.Database.SqlQueryRaw<PathState>(
            sql, workspaceId, nodeId, nameof(KnowledgeNodeType.Article), nameof(KnowledgeNodeStatus.Active), movedNodeId)
            .ToListAsync(cancellationToken);
        return results.Single();
    }

    public static Task<List<ContextRow>> ReadContextAsync(
        KnowledgeDbContext dbContext,
        Guid workspaceId,
        Guid nodeId,
        int ancestorLimit,
        CancellationToken cancellationToken)
    {
        // Fetch one extra ancestor so clients can distinguish a suffix from the full path.
        const string sql = Lineage + """
            , ordered_path AS (
                SELECT "Id", "ParentId", 0 AS depth FROM lineage WHERE "Id" = {1}
                UNION ALL
                SELECT parent."Id", parent."ParentId", child.depth + 1
                FROM ordered_path AS child
                JOIN lineage AS parent ON parent."Id" = child."ParentId"
                WHERE child.depth < {4}
            )
            SELECT n."Id", n."ParentId", n."Status", n."StructureVersion", r."Title"
            FROM ordered_path AS p
            JOIN "KnowledgeNodes" AS n ON n."WorkspaceId" = {0} AND n."Id" = p."Id"
            JOIN "KnowledgeRevisions" AS r
              ON r."WorkspaceId" = {0} AND r."NodeId" = n."Id" AND r."Id" = n."CurrentRevisionId"
            WHERE EXISTS (SELECT 1 FROM lineage WHERE "ParentId" IS NULL)
              AND NOT EXISTS (SELECT 1 FROM lineage WHERE "Status" <> {3})
            ORDER BY p.depth
            """;

        return dbContext.Database.SqlQueryRaw<ContextRow>(
            sql, workspaceId, nodeId, nameof(KnowledgeNodeType.Article), nameof(KnowledgeNodeStatus.Active), ancestorLimit + 1)
            .ToListAsync(cancellationToken);
    }

    internal sealed record PathState(bool ReachesRoot, bool IsActive, bool ContainsMovedNode);

    internal sealed record ContextRow(Guid Id, Guid? ParentId, string Status, int StructureVersion, string Title);
}
