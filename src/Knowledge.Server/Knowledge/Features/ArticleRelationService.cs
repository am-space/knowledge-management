using Knowledge.Server.Common;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Workspaces.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Knowledge.Server.Knowledge.Features;

internal sealed class ArticleRelationService(KnowledgeDbContext dbContext, TimeProvider timeProvider)
{
    public async Task<ArticleRelationResult> CreateAsync(
        AuthorizedWorkspaceContext workspace, Guid sourceId, Guid targetId, string? type,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (!KnowledgeRelation.IsSupported(type))
        {
            errors["type"] = ["Type must be relates_to, depends_on or supersedes."];
        }

        if (sourceId == targetId)
        {
            errors["targetId"] = ["An Article cannot relate to itself."];
        }

        if (errors.Count != 0)
        {
            return new(ArticleRelationResultStatus.ValidationFailed, Errors: errors);
        }

        await using var transaction = await WorkspaceWriteTransaction.BeginAsync(
            dbContext, workspace.WorkspaceId, cancellationToken);
        var endpointStatus = await CheckEndpointsAsync(workspace, sourceId, targetId, cancellationToken);
        if (endpointStatus != ArticleRelationResultStatus.Success)
        {
            return new(endpointStatus);
        }

        var relationType = type!;
        var (source, target) = KnowledgeRelation.OrderEndpoints(relationType, sourceId, targetId);
        if (await dbContext.KnowledgeRelations.AnyAsync(relation => relation.WorkspaceId == workspace.WorkspaceId &&
            relation.SourceNodeId == source && relation.TargetNodeId == target &&
            relation.Type == relationType && relation.RemovedAt == null, cancellationToken))
        {
            return new(ArticleRelationResultStatus.Duplicate);
        }

        if (relationType != KnowledgeRelation.RelatesTo && await ArticleRelationQueries.WouldCreateCycleAsync(
            dbContext, workspace.WorkspaceId, relationType, source, target, cancellationToken))
        {
            return new(ArticleRelationResultStatus.Cycle);
        }

        var created = KnowledgeRelation.Create(
            workspace.WorkspaceId, sourceId, targetId, relationType, workspace.ActorId, GetTimestamp());
        dbContext.KnowledgeRelations.Add(created);
        await SaveAsync(created, transaction, cancellationToken);
        return new(ArticleRelationResultStatus.Success, new ArticleRelation(
            created.Id, created.WorkspaceId, created.SourceNodeId, created.TargetNodeId, created.Type,
            ArticleRelation.DirectionFrom(created.Type, created.SourceNodeId, sourceId), created.CreatedAt, created.CreatedBy));
    }

    public async Task<ArticleRelationResultStatus> RemoveAsync(
        AuthorizedWorkspaceContext workspace, Guid relationId, CancellationToken cancellationToken)
    {
        await using var transaction = await WorkspaceWriteTransaction.BeginAsync(
            dbContext, workspace.WorkspaceId, cancellationToken);
        var relation = await dbContext.KnowledgeRelations.AsNoTracking().SingleOrDefaultAsync(
            item => item.WorkspaceId == workspace.WorkspaceId && item.Id == relationId, cancellationToken);
        if (relation is null)
        {
            return ArticleRelationResultStatus.RelationNotFound;
        }

        if (relation.RemovedAt is not null)
        {
            return ArticleRelationResultStatus.Success;
        }

        var endpointStatus = await CheckEndpointsAsync(
            workspace, relation.SourceNodeId, relation.TargetNodeId, cancellationToken);
        if (endpointStatus != ArticleRelationResultStatus.Success)
        {
            return endpointStatus;
        }

        dbContext.KnowledgeRelations.Attach(relation);
        relation.RecordRemoval(workspace.ActorId, GetTimestamp());
        await SaveAsync(relation, transaction, cancellationToken);
        return ArticleRelationResultStatus.Success;
    }

    public async Task<ArticleRelationResult> ListAsync(
        AuthorizedWorkspaceContext workspace, Guid articleId, int pageSize, string? cursor,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (pageSize is < 1 or > KeysetPagination.MaximumPageSize)
        {
            errors["pageSize"] = ["Page size must be an integer between 1 and 100."];
        }

        var continuation = cursor is null ? null : KeysetPagination.Decode<CursorState>(cursor);
        if (cursor is not null && (continuation is null || continuation.Version != 1 ||
            continuation.Operation != "article-relations" || continuation.WorkspaceId != workspace.WorkspaceId ||
            continuation.ActorId != workspace.ActorId || continuation.ArticleId != articleId ||
            continuation.PageSize != pageSize || continuation.Id == Guid.Empty ||
            continuation.CreatedAt.Offset != TimeSpan.Zero))
        {
            errors["cursor"] = ["Cursor is invalid for this Article relation list."];
        }

        if (errors.Count != 0)
        {
            return new(ArticleRelationResultStatus.ValidationFailed, Errors: errors);
        }

        var rows = await ArticleRelationQueries.ReadPageAsync(dbContext, workspace.WorkspaceId, articleId,
            pageSize + 1, continuation?.CreatedAt, continuation?.Id, cancellationToken);
        if (rows is null)
        {
            return new(ArticleRelationResultStatus.ArticleNotFound);
        }

        string? nextCursor = null;
        if (rows.Count > pageSize)
        {
            rows.RemoveAt(pageSize);
            var last = rows[^1].Relation;
            nextCursor = KeysetPagination.Encode(new CursorState(
                1, "article-relations", workspace.WorkspaceId, workspace.ActorId, articleId, pageSize, last.CreatedAt, last.Id));
        }

        return new(ArticleRelationResultStatus.Success, Page: new ArticleRelationPage(
            rows.Select(row => row.Relation).ToList(), nextCursor,
            rows.Select(row => row.Neighbor).DistinctBy(neighbor => neighbor.Id).ToList()));
    }

    private async Task<ArticleRelationResultStatus> CheckEndpointsAsync(
        AuthorizedWorkspaceContext workspace, Guid sourceId, Guid targetId, CancellationToken cancellationToken)
    {
        var source = await ArticleHierarchyQueries.ReadRecoveryStateAsync(
            dbContext, workspace.WorkspaceId, sourceId, cancellationToken);
        var target = await ArticleHierarchyQueries.ReadRecoveryStateAsync(
            dbContext, workspace.WorkspaceId, targetId, cancellationToken);
        if (source is null || target is null)
        {
            return ArticleRelationResultStatus.ArticleNotFound;
        }

        return source.EffectiveStatus == "active" && target.EffectiveStatus == "active"
            ? ArticleRelationResultStatus.Success
            : ArticleRelationResultStatus.Archived;
    }

    private async Task SaveAsync(
        KnowledgeRelation relation, IDbContextTransaction transaction, CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            dbContext.Entry(relation).State = EntityState.Detached;
        }
    }

    private DateTimeOffset GetTimestamp()
    {
        var now = timeProvider.GetUtcNow();
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    private sealed record CursorState(
        int Version, string Operation, Guid WorkspaceId, Guid ActorId, Guid ArticleId, int PageSize,
        DateTimeOffset CreatedAt, Guid Id);
}

internal sealed record ArticleRelation(
    Guid Id, Guid WorkspaceId, Guid SourceId, Guid TargetId, string Type, string Direction,
    DateTimeOffset CreatedAt, Guid CreatedBy)
{
    internal static string DirectionFrom(string type, Guid sourceId, Guid articleId) =>
        type == KnowledgeRelation.RelatesTo ? "undirected" : sourceId == articleId ? "outgoing" : "incoming";
}

internal sealed record ArticleRelationNeighbor(Guid Id, string Title);

internal sealed record ArticleRelationPage(
    IReadOnlyList<ArticleRelation> Items, string? NextCursor, IReadOnlyList<ArticleRelationNeighbor> RelatedArticles);

internal sealed record ArticleRelationResult(
    ArticleRelationResultStatus Status, ArticleRelation? Relation = null, ArticleRelationPage? Page = null,
    IReadOnlyDictionary<string, string[]>? Errors = null);

internal enum ArticleRelationResultStatus
{
    Success,
    ValidationFailed,
    ArticleNotFound,
    RelationNotFound,
    Archived,
    Duplicate,
    Cycle,
}
