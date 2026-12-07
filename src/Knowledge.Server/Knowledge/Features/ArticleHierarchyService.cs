using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Workspaces.Features;
using Microsoft.EntityFrameworkCore;

namespace Knowledge.Server.Knowledge.Features;

internal sealed class ArticleHierarchyService(KnowledgeDbContext dbContext, TimeProvider timeProvider)
{
    public const int AncestorLimit = 100;

    public async Task<ArticleContext?> GetContextAsync(
        AuthorizedWorkspaceContext workspace,
        Guid nodeId,
        CancellationToken cancellationToken)
    {
        var rows = await ArticleHierarchyQueries.ReadContextAsync(
            dbContext, workspace.WorkspaceId, nodeId, AncestorLimit, cancellationToken);
        if (rows.Count == 0)
        {
            return null;
        }

        var subject = rows[0];
        var ancestors = rows.Skip(1).Take(AncestorLimit).Reverse()
            .Select(row => new ArticleAncestor(row.Id, row.ParentId, row.Title)).ToArray();
        return new ArticleContext(
            new ArticleStructure(subject.Id, workspace.WorkspaceId, subject.ParentId,
                subject.Status.ToLowerInvariant(), subject.StructureVersion),
            ancestors,
            rows.Count > AncestorLimit + 1);
    }

    public async Task<ArticleMoveResult> MoveAsync(
        AuthorizedWorkspaceContext workspace,
        Guid nodeId,
        Guid? parentId,
        int expectedStructureVersion,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (expectedStructureVersion < 1)
        {
            errors["expectedStructureVersion"] = ["Expected structure version must be positive."];
        }

        if (parentId == nodeId)
        {
            errors["parentId"] = ["An Article cannot be its own parent."];
        }

        if (errors.Count != 0)
        {
            return new ArticleMoveResult(ArticleMoveStatus.ValidationFailed, Errors: errors);
        }

        await using var transaction = await WorkspaceWriteTransaction.BeginAsync(
            dbContext, workspace.WorkspaceId, cancellationToken);
        var articles = dbContext.KnowledgeNodes.Where(node => node.WorkspaceId == workspace.WorkspaceId &&
            node.Type == KnowledgeNodeType.Article && node.CurrentRevisionId != null);
        var subject = await articles.AsNoTracking().SingleOrDefaultAsync(node => node.Id == nodeId, cancellationToken);
        if (subject is null || (parentId is Guid destinationId &&
            !await articles.AnyAsync(node => node.Id == destinationId, cancellationToken)))
        {
            return new ArticleMoveResult(ArticleMoveStatus.NotFound);
        }

        if (subject.StructureVersion != expectedStructureVersion)
        {
            return new ArticleMoveResult(ArticleMoveStatus.StructureConflict,
                CurrentStructureVersion: subject.StructureVersion);
        }

        var origin = await ArticleHierarchyQueries.InspectAsync(
            dbContext, workspace.WorkspaceId, nodeId, nodeId, cancellationToken);
        var destination = parentId is Guid parent
            ? await ArticleHierarchyQueries.InspectAsync(
                dbContext, workspace.WorkspaceId, parent, nodeId, cancellationToken)
            : null;
        if (!origin.IsActive || destination is { IsActive: false })
        {
            return new ArticleMoveResult(ArticleMoveStatus.Archived);
        }

        if (!origin.ReachesRoot || destination is { ReachesRoot: false } or { ContainsMovedNode: true })
        {
            return new ArticleMoveResult(ArticleMoveStatus.HierarchyConflict);
        }

        var structure = new ArticleStructure(
            subject.Id, subject.WorkspaceId, subject.ParentId, subject.Status.ToString().ToLowerInvariant(),
            subject.StructureVersion);
        if (parentId == subject.ParentId)
        {
            return new ArticleMoveResult(ArticleMoveStatus.Moved, structure);
        }

        var now = timeProvider.GetUtcNow();
        var change = ArticleStructureChange.RecordMove(
            workspace.WorkspaceId, nodeId, expectedStructureVersion, subject.ParentId, parentId, workspace.ActorId,
            now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)));

        // The workspace guard protects ancestry. The predicate also pins the expected version.
        var updated = await articles.Where(node => node.Id == nodeId && node.StructureVersion == expectedStructureVersion)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(node => node.ParentId, parentId)
                .SetProperty(node => node.StructureVersion, change.Version), cancellationToken);
        if (updated != 1)
        {
            throw new InvalidOperationException("The locked Article changed during a move.");
        }

        dbContext.ArticleStructureChanges.Add(change);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            dbContext.Entry(change).State = EntityState.Detached;
        }

        return new ArticleMoveResult(
            ArticleMoveStatus.Moved, structure with { ParentId = parentId, StructureVersion = change.Version });
    }
}

internal sealed record ArticleStructure(Guid Id, Guid WorkspaceId, Guid? ParentId, string Status, int StructureVersion);

internal sealed record ArticleAncestor(Guid Id, Guid? ParentId, string Title);

internal sealed record ArticleContext(ArticleStructure Article, IReadOnlyList<ArticleAncestor> Ancestors, bool HasMoreAncestors);

internal sealed record ArticleMoveResult(
    ArticleMoveStatus Status,
    ArticleStructure? Article = null,
    int? CurrentStructureVersion = null,
    IReadOnlyDictionary<string, string[]>? Errors = null);

internal enum ArticleMoveStatus
{
    Moved,
    ValidationFailed,
    NotFound,
    StructureConflict,
    HierarchyConflict,
    Archived,
}
