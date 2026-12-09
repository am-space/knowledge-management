using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Workspaces.Domain;
using Knowledge.Server.Workspaces.Features;
using Microsoft.EntityFrameworkCore;

namespace Knowledge.Server.Infrastructure.Persistence;

internal static class WorkspaceImportWriter
{
    private const long ImportLockId = 0x4B4E4F57494D5054;
    private const int SqliteIdLookupBatchSize = 900;

    public static async Task<WorkspaceImportSummary> SaveAsync(
        KnowledgeDbContext db, Guid workspaceId, WorkspaceExportDocument document, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (document.Articles.Count == 0)
        {
            return new(workspaceId, 0, 0, 0, 0, 0, 0, 0);
        }

        var postgres = db.Database.IsNpgsql();
        if (postgres)
        {
            // Imports into different workspaces can compete for the same global IDs.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock({ImportLockId})", cancellationToken);
        }

        var articleIds = await FindRemapsAsync(db.KnowledgeNodes.Select(node => node.Id),
            document.Articles.Select(article => article.Id).ToArray(), batchForSqlite: !postgres, cancellationToken);
        var revisionIds = await FindRemapsAsync(db.KnowledgeRevisions.Select(revision => revision.Id),
            document.Revisions.Select(revision => revision.Id).ToArray(), batchForSqlite: !postgres, cancellationToken);
        var relationIds = await FindRemapsAsync(db.KnowledgeRelations.Select(relation => relation.Id),
            document.Relations.Select(relation => relation.Id).ToArray(), batchForSqlite: !postgres, cancellationToken);

        var actorIds = document.Articles.Select(article => article.CreatedBy)
            .Concat(document.Revisions.Select(revision => revision.CreatedBy))
            .Concat(document.StructureChanges.Select(change => change.ActorId))
            .Concat(document.Relations.Select(relation => relation.CreatedBy))
            .Concat(document.Relations.Where(relation => relation.RemovedBy.HasValue).Select(relation => relation.RemovedBy!.Value));
        var actors = actorIds.Distinct().ToDictionary(id => id,
            _ => new User(Guid.NewGuid(), "Imported author", Timestamp(now.UtcDateTime)));
        db.Users.AddRange(actors.Values);

        var revisions = document.Revisions.ToLookup(revision => revision.NodeId);
        foreach (var article in document.Articles)
        {
            var articleId = Remap(articleIds, article.Id);
            var history = revisions[article.Id].OrderBy(revision => revision.Version)
                .Select(revision => new KnowledgeRevision(Remap(revisionIds, revision.Id), workspaceId,
                    articleId, revision.Version, revision.Title, revision.ContentMarkdown,
                    actors[revision.CreatedBy].Id, Timestamp(revision.CreatedAt)))
                .ToArray();
            db.KnowledgeNodes.Add(KnowledgeNode.ImportArticle(
                RemapParent(article.ParentId), RemapParent(article.InitialParentId), Status(article.Status),
                article.StructureVersion, actors[article.CreatedBy].Id, Timestamp(article.CreatedAt), history));
        }

        foreach (var change in document.StructureChanges)
        {
            var articleId = Remap(articleIds, change.NodeId);
            var actorId = actors[change.ActorId].Id;
            var occurredAt = Timestamp(change.OccurredAt);
            db.ArticleStructureChanges.Add(change.Operation == "move"
                ? ArticleStructureChange.RecordMove(workspaceId, articleId, change.PreviousVersion,
                    RemapParent(change.PreviousParentId), RemapParent(change.ParentId), actorId, occurredAt)
                : ArticleStructureChange.RecordStatus(workspaceId, articleId, change.PreviousVersion,
                    Status(change.PreviousStatus!), Status(change.Status!), actorId, occurredAt));
        }

        foreach (var relation in document.Relations)
        {
            var imported = KnowledgeRelation.Create(workspaceId, Remap(articleIds, relation.SourceId),
                Remap(articleIds, relation.TargetId), relation.Type, actors[relation.CreatedBy].Id,
                Timestamp(relation.CreatedAt), Remap(relationIds, relation.Id));
            if (relation.RemovedAt is DateTime removedAt)
            {
                imported.RecordRemoval(actors[relation.RemovedBy!.Value].Id, Timestamp(removedAt));
            }

            db.KnowledgeRelations.Add(imported);
        }

        await db.SaveChangesAsync(cancellationToken);
        return new(workspaceId, document.Articles.Count, document.Revisions.Count, document.StructureChanges.Count,
            document.Relations.Count, articleIds.Count, revisionIds.Count, relationIds.Count);

        Guid? RemapParent(Guid? id) => id is Guid value ? Remap(articleIds, value) : null;

        DateTimeOffset Timestamp(DateTime timestamp) => postgres
            ? new DateTimeOffset(timestamp.AddTicks(-(timestamp.Ticks % TimeSpan.TicksPerMicrosecond)))
            : new DateTimeOffset(timestamp);
    }

    private static async Task<Dictionary<Guid, Guid>> FindRemapsAsync(
        IQueryable<Guid> persistedIds, Guid[] incomingIds, bool batchForSqlite, CancellationToken cancellationToken)
    {
        if (incomingIds.Length == 0)
        {
            return [];
        }

        // SQLite can bind one parameter per ID. Bound each lookup within the import transaction.
        IEnumerable<Guid[]> batches = batchForSqlite ? incomingIds.Chunk(SqliteIdLookupBatchSize) : [incomingIds];
        var reserved = incomingIds.ToHashSet();
        var remaps = new Dictionary<Guid, Guid>();
        foreach (var batch in batches)
        {
            var collisions = await persistedIds.Where(id => batch.Contains(id)).ToListAsync(cancellationToken);
            foreach (var collision in collisions)
            {
                var replacement = Guid.NewGuid();
                while (!reserved.Add(replacement))
                {
                    replacement = Guid.NewGuid();
                }

                remaps.Add(collision, replacement);
            }
        }

        return remaps;
    }

    private static Guid Remap(Dictionary<Guid, Guid> remaps, Guid sourceId) => remaps.GetValueOrDefault(sourceId, sourceId);

    private static KnowledgeNodeStatus Status(string status) =>
        status == "archived" ? KnowledgeNodeStatus.Archived : KnowledgeNodeStatus.Active;
}
