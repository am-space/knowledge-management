using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Workspaces.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Knowledge.Server.Knowledge.Features;

internal sealed class ArticleHierarchyService(KnowledgeDbContext dbContext, TimeProvider timeProvider)
{
    public const int AncestorLimit = 100;

    public Task<ArticleRecoveryState?> GetRecoveryStateAsync(
        AuthorizedWorkspaceContext workspace, Guid nodeId, CancellationToken cancellationToken) =>
        ArticleHierarchyQueries.ReadRecoveryStateAsync(dbContext, workspace.WorkspaceId, nodeId, cancellationToken);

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

    public async Task<ArticleStructureResult> MoveAsync(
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
            return new ArticleStructureResult(ArticleStructureResultStatus.ValidationFailed, Errors: errors);
        }

        await using var transaction = await WorkspaceWriteTransaction.BeginAsync(
            dbContext, workspace.WorkspaceId, cancellationToken);
        var articles = ScopedArticles(workspace);
        var subject = await articles.SingleOrDefaultAsync(node => node.Id == nodeId, cancellationToken);
        if (subject is null || (parentId is Guid destinationId &&
            !await articles.AnyAsync(node => node.Id == destinationId, cancellationToken)))
        {
            return new ArticleStructureResult(ArticleStructureResultStatus.NotFound);
        }

        if (subject.StructureVersion != expectedStructureVersion)
        {
            return Conflict(subject);
        }

        var origin = await ArticleHierarchyQueries.InspectAsync(
            dbContext, workspace.WorkspaceId, nodeId, nodeId, cancellationToken);
        var destination = parentId is Guid parent
            ? await ArticleHierarchyQueries.InspectAsync(
                dbContext, workspace.WorkspaceId, parent, nodeId, cancellationToken)
            : null;
        if (!origin.IsActive || destination is { IsActive: false })
        {
            return new ArticleStructureResult(ArticleStructureResultStatus.Archived);
        }

        if (!origin.ReachesRoot || destination is { ReachesRoot: false } or { ContainsMovedNode: true })
        {
            return new ArticleStructureResult(ArticleStructureResultStatus.HierarchyConflict);
        }

        if (parentId == subject.ParentId)
        {
            return Success(subject, subject.ParentId, subject.Status, subject.StructureVersion);
        }

        var change = ArticleStructureChange.RecordMove(
            workspace.WorkspaceId, nodeId, expectedStructureVersion, subject.ParentId, parentId, workspace.ActorId,
            GetTimestamp());
        await SaveChangeAsync(articles, change, transaction, cancellationToken);
        return Success(subject, parentId, subject.Status, change.Version);
    }

    public async Task<ArticleStructureResult> SetStatusAsync(
        AuthorizedWorkspaceContext workspace,
        Guid nodeId,
        KnowledgeNodeStatus status,
        int expectedStructureVersion,
        CancellationToken cancellationToken)
    {
        if (expectedStructureVersion < 1)
        {
            return new ArticleStructureResult(ArticleStructureResultStatus.ValidationFailed,
                Errors: new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["expectedStructureVersion"] = ["Expected structure version must be positive."],
                });
        }

        await using var transaction = await WorkspaceWriteTransaction.BeginAsync(
            dbContext, workspace.WorkspaceId, cancellationToken);
        var articles = ScopedArticles(workspace);
        var subject = await articles.SingleOrDefaultAsync(node => node.Id == nodeId, cancellationToken);
        if (subject is null)
        {
            return new ArticleStructureResult(ArticleStructureResultStatus.NotFound);
        }

        if (subject.StructureVersion != expectedStructureVersion)
        {
            return Conflict(subject);
        }

        if (subject.ParentId is Guid parent &&
            !await ArticleHierarchyQueries.ActiveArticle(dbContext, workspace.WorkspaceId, parent)
                .AnyAsync(cancellationToken))
        {
            return new ArticleStructureResult(ArticleStructureResultStatus.Archived);
        }

        if (subject.Status == status)
        {
            return Success(subject, subject.ParentId, subject.Status, subject.StructureVersion);
        }

        var change = ArticleStructureChange.RecordStatus(
            workspace.WorkspaceId, nodeId, expectedStructureVersion, subject.Status, status, workspace.ActorId,
            GetTimestamp());
        await SaveChangeAsync(articles, change, transaction, cancellationToken);
        return Success(subject, subject.ParentId, status, change.Version);
    }

    private IQueryable<KnowledgeNode> ScopedArticles(AuthorizedWorkspaceContext workspace) =>
        dbContext.KnowledgeNodes.AsNoTracking().Where(node => node.WorkspaceId == workspace.WorkspaceId &&
            node.Type == KnowledgeNodeType.Article && node.CurrentRevisionId != null);

    private async Task SaveChangeAsync(
        IQueryable<KnowledgeNode> articles,
        ArticleStructureChange change,
        IDbContextTransaction transaction,
        CancellationToken cancellationToken)
    {
        var target = articles.Where(node => node.Id == change.NodeId && node.StructureVersion == change.PreviousVersion);
        var updated = change.Status is { } status
            ? await target.ExecuteUpdateAsync(setters => setters
                .SetProperty(node => node.Status, status)
                .SetProperty(node => node.StructureVersion, change.Version), cancellationToken)
            : await target.ExecuteUpdateAsync(setters => setters
                .SetProperty(node => node.ParentId, change.ParentId)
                .SetProperty(node => node.StructureVersion, change.Version), cancellationToken);
        if (updated != 1)
        {
            throw new InvalidOperationException("The locked Article changed during a structural update.");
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
    }

    private DateTimeOffset GetTimestamp()
    {
        var now = timeProvider.GetUtcNow();
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    private static ArticleStructureResult Conflict(KnowledgeNode subject) =>
        new(ArticleStructureResultStatus.StructureConflict, CurrentStructureVersion: subject.StructureVersion);

    private static ArticleStructureResult Success(
        KnowledgeNode subject, Guid? parentId, KnowledgeNodeStatus status, int structureVersion) =>
        new(ArticleStructureResultStatus.Success, new ArticleStructure(
            subject.Id, subject.WorkspaceId, parentId, status.ToString().ToLowerInvariant(), structureVersion));
}

internal sealed record ArticleStructure(Guid Id, Guid WorkspaceId, Guid? ParentId, string Status, int StructureVersion);

internal sealed record ArticleRecoveryState(
    Guid Id, Guid WorkspaceId, Guid? ParentId, string Status, int StructureVersion, string EffectiveStatus);

internal sealed record ArticleAncestor(Guid Id, Guid? ParentId, string Title);

internal sealed record ArticleContext(ArticleStructure Article, IReadOnlyList<ArticleAncestor> Ancestors, bool HasMoreAncestors);

internal sealed record ArticleStructureResult(
    ArticleStructureResultStatus Status,
    ArticleStructure? Article = null,
    int? CurrentStructureVersion = null,
    IReadOnlyDictionary<string, string[]>? Errors = null);

internal enum ArticleStructureResultStatus
{
    Success,
    ValidationFailed,
    NotFound,
    StructureConflict,
    HierarchyConflict,
    Archived,
}
