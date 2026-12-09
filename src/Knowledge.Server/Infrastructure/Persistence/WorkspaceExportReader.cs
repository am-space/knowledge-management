using System.Data;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Workspaces.Features;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Knowledge.Server.Infrastructure.Persistence;

internal static class WorkspaceExportReader
{
    public static async Task<WorkspaceExportResult> ReadAsync(
        KnowledgeDbContext dbContext,
        Func<CancellationToken, Task<WorkspaceInfo?>> loadOwnedWorkspace,
        CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsSqlite())
        {
            await using var snapshot = await dbContext.Database.BeginTransactionAsync(
                IsolationLevel.RepeatableRead, cancellationToken);
            return await ReadDocumentAsync(dbContext, loadOwnedWorkspace, cancellationToken);
        }

        await dbContext.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var connection = (SqliteConnection)dbContext.Database.GetDbConnection();
            // A deferred read transaction keeps the first read's snapshot without reserving the writer.
            await using var snapshot = connection.BeginTransaction(deferred: true);
            await using var enlistment = await dbContext.Database.UseTransactionAsync(snapshot, cancellationToken);
            return await ReadDocumentAsync(dbContext, loadOwnedWorkspace, cancellationToken);
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync();
        }
    }

    private static async Task<WorkspaceExportResult> ReadDocumentAsync(
        KnowledgeDbContext dbContext,
        Func<CancellationToken, Task<WorkspaceInfo?>> loadOwnedWorkspace,
        CancellationToken cancellationToken)
    {
        var workspace = await loadOwnedWorkspace(cancellationToken);
        if (workspace is null)
        {
            return new();
        }

        var workspaceArticles = dbContext.KnowledgeNodes.AsNoTracking()
            .Where(node => node.WorkspaceId == workspace.Id && node.Type == KnowledgeNodeType.Article);
        var articleIds = workspaceArticles.Select(node => node.Id);
        var articles = await workspaceArticles
            .OrderBy(node => node.Id)
            .Select(node => new WorkspaceExportArticle(
                node.Id, node.ParentId, node.InitialParentId, (Guid?)node.CurrentRevision!.Id ?? Guid.Empty,
                StatusName(node.Status), node.StructureVersion, ToUtc(node.CreatedAt), node.CreatedBy))
            .ToListAsync(cancellationToken);

        var missingRevision = articles.FirstOrDefault(article => article.CurrentRevisionId == Guid.Empty);
        if (missingRevision is not null)
        {
            return new(Failure: new(missingRevision.Id, WorkspaceExportFailureReason.MissingCurrentRevision));
        }

        var includedIds = articles.Select(article => article.Id).ToHashSet();
        var missingParent = articles.FirstOrDefault(article =>
            IsOutsideExport(article.ParentId, includedIds) || IsOutsideExport(article.InitialParentId, includedIds));
        if (missingParent is not null)
        {
            return new(Failure: new(missingParent.Id, WorkspaceExportFailureReason.MissingHierarchyReference));
        }

        var revisions = await dbContext.KnowledgeRevisions.AsNoTracking()
            .Where(revision => revision.WorkspaceId == workspace.Id && articleIds.Contains(revision.NodeId))
            .OrderBy(revision => revision.NodeId).ThenBy(revision => revision.Version)
            .Select(revision => new WorkspaceExportRevision(
                revision.Id, revision.NodeId, revision.Version, revision.Title, revision.ContentMarkdown,
                ToUtc(revision.CreatedAt), revision.CreatedBy))
            .ToListAsync(cancellationToken);
        var structureChanges = await dbContext.ArticleStructureChanges.AsNoTracking()
            .Where(change => change.WorkspaceId == workspace.Id && articleIds.Contains(change.NodeId))
            .OrderBy(change => change.NodeId).ThenBy(change => change.Version)
            .Select(change => new WorkspaceExportStructureChange(
                change.NodeId, change.PreviousVersion, change.Version, change.Operation,
                change.PreviousParentId, change.ParentId,
                change.PreviousStatus.HasValue ? StatusName(change.PreviousStatus.Value) : null,
                change.Status.HasValue ? StatusName(change.Status.Value) : null,
                ToUtc(change.OccurredAt), change.ActorId))
            .ToListAsync(cancellationToken);

        var missingHistoricalParent = structureChanges.FirstOrDefault(change =>
            IsOutsideExport(change.PreviousParentId, includedIds) || IsOutsideExport(change.ParentId, includedIds));
        if (missingHistoricalParent is not null)
        {
            return new(Failure: new(missingHistoricalParent.NodeId, WorkspaceExportFailureReason.MissingHierarchyReference));
        }

        var relations = await dbContext.KnowledgeRelations.AsNoTracking()
            .Where(relation => relation.WorkspaceId == workspace.Id &&
                articleIds.Contains(relation.SourceNodeId) && articleIds.Contains(relation.TargetNodeId))
            .OrderBy(relation => relation.Id)
            .Select(relation => new WorkspaceExportRelation(
                relation.Id, relation.SourceNodeId, relation.TargetNodeId, relation.Type,
                ToUtc(relation.CreatedAt), relation.CreatedBy, ToUtc(relation.RemovedAt), relation.RemovedBy))
            .ToListAsync(cancellationToken);

        return new(Document: new WorkspaceExportDocument(
            WorkspaceExportDocument.CurrentFormatVersion,
            new WorkspaceExportMetadata(workspace.Id, workspace.Name, workspace.CreatedAt.UtcDateTime, workspace.CreatedBy),
            articles, revisions, structureChanges, relations));
    }

    private static bool IsOutsideExport(Guid? articleId, HashSet<Guid> includedIds) =>
        articleId is Guid id && !includedIds.Contains(id);

    // Convert timestamps after materialization so providers yield the same UTC JSON values.
    private static DateTime ToUtc(DateTimeOffset value) => value.UtcDateTime;

    private static DateTime? ToUtc(DateTimeOffset? value) => value?.UtcDateTime;

    private static string StatusName(KnowledgeNodeStatus status) => status switch
    {
        KnowledgeNodeStatus.Active => "active",
        KnowledgeNodeStatus.Archived => "archived",
        _ => throw new InvalidOperationException("The Article status is not supported by export format version 1."),
    };
}
