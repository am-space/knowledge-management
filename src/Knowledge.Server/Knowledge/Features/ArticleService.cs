using Knowledge.Server.Common;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Workspaces.Features;
using Microsoft.EntityFrameworkCore;

namespace Knowledge.Server.Knowledge.Features;

public sealed class ArticleService(
    KnowledgeDbContext dbContext,
    IWorkspaceContext workspaceContext,
    TimeProvider timeProvider)
{
    public Task<ArticleResult> CreateAsync(
        string? title,
        string? contentMarkdown,
        CancellationToken cancellationToken = default) =>
        CreateAsync(workspaceContext, title, contentMarkdown, null, cancellationToken);

    public Task<ArticleResult> CreateAsync(
        AuthorizedWorkspaceContext workspace,
        string? title,
        string? contentMarkdown,
        Guid? parentId,
        CancellationToken cancellationToken = default) =>
        CreateAsync((IWorkspaceContext)workspace, title, contentMarkdown, parentId, cancellationToken);

    private async Task<ArticleResult> CreateAsync(
        IWorkspaceContext workspace,
        string? title,
        string? contentMarkdown,
        Guid? parentId,
        CancellationToken cancellationToken)
    {
        var validation = ValidateContent(title, contentMarkdown);
        if (validation is not null)
        {
            return validation;
        }

        var nodeId = Guid.NewGuid();
        if (parentId == nodeId)
        {
            return new ArticleResult(ArticleResultStatus.ValidationFailed, Errors: new Dictionary<string, string[]>
            {
                ["parentId"] = ["An Article cannot be its own parent."],
            });
        }

        // A child checks its parent in the same transaction that saves its initial revision.
        await using var transaction = parentId is null
            ? null
            : await WorkspaceWriteTransaction.BeginAsync(dbContext, workspace.WorkspaceId, cancellationToken);
        if (parentId is Guid selectedParent && !await ActiveArticle(workspace, selectedParent).AnyAsync(cancellationToken))
        {
            return new ArticleResult(ArticleResultStatus.NotFound);
        }

        var node = KnowledgeNode.CreateArticle(
            nodeId,
            workspace.WorkspaceId,
            Guid.NewGuid(),
            title!,
            contentMarkdown!,
            workspace.ActorId,
            GetTimestamp(workspace),
            parentId);

        var revision = node.CurrentRevision!;
        dbContext.KnowledgeNodes.Add(node);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch
        {
            dbContext.Entry(revision).State = EntityState.Detached;
            dbContext.Entry(node).State = EntityState.Detached;
            throw;
        }

        return new ArticleResult(ArticleResultStatus.Created, Map(node, revision));
    }

    public Task<ArticlePageResult> ListAsync(
        AuthorizedWorkspaceContext workspace,
        Guid? parentId = null,
        int pageSize = KeysetPagination.DefaultPageSize,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        ListAsync(workspace, parentId, pageSize, cursor, includeArchived: false, cancellationToken);

    internal Task<ArticlePageResult> ListRecoveryAsync(
        AuthorizedWorkspaceContext workspace,
        Guid? parentId,
        int pageSize,
        string? cursor,
        CancellationToken cancellationToken) =>
        ListAsync(workspace, parentId, pageSize, cursor, includeArchived: true, cancellationToken);

    private async Task<ArticlePageResult> ListAsync(
        AuthorizedWorkspaceContext workspace,
        Guid? parentId,
        int pageSize,
        string? cursor,
        bool includeArchived,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (pageSize is < 1 or > KeysetPagination.MaximumPageSize)
        {
            errors["pageSize"] = ["Page size must be between 1 and 100."];
        }

        var operation = includeArchived ? "article-recovery" : "articles";
        var continuation = cursor is null ? null : KeysetPagination.Decode<CursorState>(cursor);
        if (cursor is not null &&
            (continuation is not { Version: 1 } || continuation.Operation != operation ||
             continuation.ActorId != workspace.ActorId || continuation.WorkspaceId != workspace.WorkspaceId ||
             continuation.ParentId != parentId || continuation.PageSize != pageSize ||
             continuation.Id == Guid.Empty || continuation.CreatedAt.Offset != TimeSpan.Zero))
        {
            errors["cursor"] = ["Cursor is invalid for this Article list."];
        }

        if (errors.Count != 0)
        {
            return new ArticlePageResult(ArticleResultStatus.ValidationFailed, Errors: errors);
        }

        var items = await ArticleListing.ReadAsync(
            dbContext,
            workspace.WorkspaceId,
            parentId,
            pageSize + 1,
            continuation?.CreatedAt,
            continuation?.Id,
            includeArchived,
            cancellationToken);
        if (items is null)
        {
            return new ArticlePageResult(ArticleResultStatus.NotFound);
        }

        string? nextCursor = null;
        if (items.Count > pageSize)
        {
            items.RemoveAt(pageSize);
            var last = items[^1];
            nextCursor = KeysetPagination.Encode(new CursorState(
                1, operation, workspace.ActorId, workspace.WorkspaceId, parentId, pageSize, last.CreatedAt, last.Id));
        }

        return new ArticlePageResult(ArticleResultStatus.Found, new ArticlePage(items, nextCursor));
    }

    public Task<ArticleResult> GetAsync(
        Guid nodeId,
        CancellationToken cancellationToken = default) =>
        GetAsync(workspaceContext, nodeId, cancellationToken);

    public Task<ArticleResult> GetAsync(
        AuthorizedWorkspaceContext workspace,
        Guid nodeId,
        CancellationToken cancellationToken = default) =>
        GetAsync((IWorkspaceContext)workspace, nodeId, cancellationToken);

    private async Task<ArticleResult> GetAsync(
        IWorkspaceContext workspace,
        Guid nodeId,
        CancellationToken cancellationToken)
    {
        var article = await FindCurrentArticleAsync(workspace, nodeId, cancellationToken);
        return article is null
            ? new ArticleResult(ArticleResultStatus.NotFound)
            : new ArticleResult(ArticleResultStatus.Found, article);
    }

    public async Task<ArticleRevisionPageResult> ListRevisionsAsync(
        AuthorizedWorkspaceContext workspace,
        Guid nodeId,
        int pageSize = KeysetPagination.DefaultPageSize,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        const string operation = "article-history";
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (pageSize is < 1 or > KeysetPagination.MaximumPageSize)
        {
            errors["pageSize"] = ["Page size must be between 1 and 100."];
        }

        var continuation = cursor is null ? null : KeysetPagination.Decode<RevisionCursor>(cursor);
        if (cursor is not null &&
            (continuation is not { Version: 1, BeforeVersion: > 1 } || continuation.Operation != operation ||
             continuation.ActorId != workspace.ActorId || continuation.WorkspaceId != workspace.WorkspaceId ||
             continuation.NodeId != nodeId || continuation.PageSize != pageSize))
        {
            errors["cursor"] = ["Cursor is invalid for this Article history."];
        }

        if (errors.Count != 0)
        {
            return new ArticleRevisionPageResult(ArticleResultStatus.ValidationFailed, Errors: errors);
        }

        var revisions = VisibleRevisions(workspace, nodeId);
        if (continuation is not null)
        {
            revisions = revisions.Where(revision => revision.Version < continuation.BeforeVersion);
        }

        var items = await ProjectRevisions(revisions.OrderByDescending(revision => revision.Version).Take(pageSize + 1))
            .ToListAsync(cancellationToken);
        // Every visible Article has an immutable version 1, which qualifies even on a continuation.
        if (items.Count == 0)
        {
            return new ArticleRevisionPageResult(ArticleResultStatus.NotFound);
        }

        string? nextCursor = null;
        if (items.Count > pageSize)
        {
            items.RemoveAt(pageSize);
            nextCursor = KeysetPagination.Encode(new RevisionCursor(
                1, operation, workspace.ActorId, workspace.WorkspaceId, nodeId, pageSize, items[^1].Version));
        }

        return new ArticleRevisionPageResult(
            ArticleResultStatus.Found, new ArticleRevisionPage(items, nextCursor));
    }

    public Task<ArticleRevision?> GetRevisionAsync(
        AuthorizedWorkspaceContext workspace,
        Guid nodeId,
        Guid revisionId,
        CancellationToken cancellationToken = default) =>
        ProjectRevisions(VisibleRevisions(workspace, nodeId).Where(revision => revision.Id == revisionId))
            .SingleOrDefaultAsync(cancellationToken);

    public Task<ArticleResult> RestoreRevisionAsync(
        AuthorizedWorkspaceContext workspace,
        Guid nodeId,
        Guid revisionId,
        int expectedRevisionVersion,
        CancellationToken cancellationToken = default)
    {
        if (expectedRevisionVersion < 1)
        {
            return Task.FromResult(new ArticleResult(ArticleResultStatus.ValidationFailed, Errors:
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["expectedRevisionVersion"] = ["Expected revision version must be positive."],
                }));
        }

        return AppendRevisionAsync(
            workspace, nodeId, expectedRevisionVersion, title: null, contentMarkdown: null, revisionId, cancellationToken);
    }

    public Task<ArticleResult> UpdateAsync(
        Guid nodeId,
        int expectedRevisionVersion,
        string? title,
        string? contentMarkdown,
        CancellationToken cancellationToken = default) =>
        UpdateAsync(workspaceContext, nodeId, expectedRevisionVersion, title, contentMarkdown, cancellationToken);

    public Task<ArticleResult> UpdateAsync(
        AuthorizedWorkspaceContext workspace,
        Guid nodeId,
        int expectedRevisionVersion,
        string? title,
        string? contentMarkdown,
        CancellationToken cancellationToken = default) =>
        UpdateAsync((IWorkspaceContext)workspace, nodeId, expectedRevisionVersion, title, contentMarkdown, cancellationToken);

    private Task<ArticleResult> UpdateAsync(
        IWorkspaceContext workspace,
        Guid nodeId,
        int expectedRevisionVersion,
        string? title,
        string? contentMarkdown,
        CancellationToken cancellationToken)
    {
        var validation = ValidateUpdate(expectedRevisionVersion, title, contentMarkdown);
        return validation is not null
            ? Task.FromResult(validation)
            : AppendRevisionAsync(
                workspace, nodeId, expectedRevisionVersion, title, contentMarkdown, restoreRevisionId: null, cancellationToken);
    }

    private async Task<ArticleResult> AppendRevisionAsync(
        IWorkspaceContext workspace,
        Guid nodeId,
        int expectedRevisionVersion,
        string? title,
        string? contentMarkdown,
        Guid? restoreRevisionId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await WorkspaceWriteTransaction.BeginAsync(
            dbContext, workspace.WorkspaceId, cancellationToken);
        var current = await ActiveArticle(workspace, nodeId)
            .AsNoTracking()
            .Select(node => new CurrentArticle(
                node.Id,
                node.ParentId,
                node.CreatedAt,
                node.CreatedBy,
                node.CurrentRevisionId,
                node.CurrentRevision == null ? 0 : node.CurrentRevision.Version,
                node.Status,
                node.StructureVersion))
            .SingleOrDefaultAsync(cancellationToken);

        if (current is null || current.CurrentRevisionId is null)
        {
            return new ArticleResult(ArticleResultStatus.NotFound);
        }

        if (restoreRevisionId is Guid revisionId)
        {
            var source = await Revisions(workspace, nodeId)
                .Where(revision => revision.Id == revisionId)
                .Select(revision => new { revision.Title, revision.ContentMarkdown })
                .SingleOrDefaultAsync(cancellationToken);
            if (source is null)
            {
                return new ArticleResult(ArticleResultStatus.RevisionNotFound);
            }

            title = source.Title;
            contentMarkdown = source.ContentMarkdown;
        }

        if (current.Version != expectedRevisionVersion)
        {
            return Conflict(current.Version);
        }

        var revision = new KnowledgeRevision(
            Guid.NewGuid(),
            workspace.WorkspaceId,
            nodeId,
            checked(expectedRevisionVersion + 1),
            title!,
            contentMarkdown!,
            workspace.ActorId,
            GetTimestamp(workspace));

        dbContext.KnowledgeRevisions.Add(revision);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);

            var updated = await dbContext.KnowledgeNodes
                .Where(node =>
                    node.WorkspaceId == workspace.WorkspaceId && node.Type == KnowledgeNodeType.Article &&
                    node.Status == KnowledgeNodeStatus.Active &&
                    node.Id == nodeId &&
                    node.CurrentRevisionId == current.CurrentRevisionId)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        node => node.CurrentRevisionId,
                        revision.Id),
                    cancellationToken);

            if (updated == 0)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                dbContext.Entry(revision).State = EntityState.Detached;
                return await ResolveRejectedUpdateAsync(
                        workspace,
                        nodeId,
                        expectedRevisionVersion,
                        cancellationToken)
                    ?? throw new InvalidOperationException(
                        "The Article pointer update was rejected without a revision conflict.");
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            dbContext.Entry(revision).State = EntityState.Detached;

            var rejected = await ResolveRejectedUpdateAsync(
                workspace,
                nodeId,
                expectedRevisionVersion,
                cancellationToken);
            if (rejected is not null)
            {
                return rejected;
            }

            throw;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            dbContext.Entry(revision).State = EntityState.Detached;
            throw;
        }

        return new ArticleResult(
            ArticleResultStatus.Updated,
            new Article(
                current.Id,
                KnowledgeNodeType.Article,
                current.CreatedAt,
                current.CreatedBy,
                Map(revision))
            {
                WorkspaceId = workspace.WorkspaceId,
                ParentId = current.ParentId,
                Status = current.Status,
                StructureVersion = current.StructureVersion,
            });
    }

    private async Task<Article?> FindCurrentArticleAsync(
        IWorkspaceContext workspace,
        Guid nodeId,
        CancellationToken cancellationToken) =>
        await ActiveArticle(workspace, nodeId)
            .AsNoTracking()
            .Select(node => new Article(
                node.Id,
                node.Type,
                node.CreatedAt,
                node.CreatedBy,
                new ArticleRevision(
                    node.CurrentRevision!.Id,
                    node.CurrentRevision.Version,
                    node.CurrentRevision.Title,
                    node.CurrentRevision.ContentMarkdown,
                    node.CurrentRevision.CreatedAt,
                    node.CurrentRevision.CreatedBy))
                {
                    WorkspaceId = node.WorkspaceId,
                    ParentId = node.ParentId,
                    Status = node.Status,
                    StructureVersion = node.StructureVersion,
                })
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<ArticleResult?> ResolveRejectedUpdateAsync(
        IWorkspaceContext workspace,
        Guid nodeId,
        int expectedRevisionVersion,
        CancellationToken cancellationToken)
    {
        var version = await ActiveArticle(workspace, nodeId)
            .AsNoTracking()
            .Select(node => node.CurrentRevision == null ? (int?)null : node.CurrentRevision.Version)
            .SingleOrDefaultAsync(cancellationToken);

        if (version is null)
        {
            return new ArticleResult(ArticleResultStatus.NotFound);
        }

        return version.Value != expectedRevisionVersion
            ? Conflict(version.Value)
            : null;
    }

    private IQueryable<KnowledgeNode> ActiveArticle(IWorkspaceContext workspace, Guid nodeId) =>
        ArticleHierarchyQueries.ActiveArticle(dbContext, workspace.WorkspaceId, nodeId);

    private IQueryable<KnowledgeRevision> Revisions(IWorkspaceContext workspace, Guid nodeId) =>
        dbContext.KnowledgeRevisions.AsNoTracking()
            .Where(revision => revision.WorkspaceId == workspace.WorkspaceId && revision.NodeId == nodeId);

    private IQueryable<KnowledgeRevision> VisibleRevisions(AuthorizedWorkspaceContext workspace, Guid nodeId)
    {
        var article = ActiveArticle(workspace, nodeId);
        return Revisions(workspace, nodeId).Where(_ => article.Any());
    }

    private static IQueryable<ArticleRevision> ProjectRevisions(IQueryable<KnowledgeRevision> revisions) =>
        revisions.Select(revision => new ArticleRevision(
            revision.Id, revision.Version, revision.Title, revision.ContentMarkdown,
            revision.CreatedAt, revision.CreatedBy));

    private DateTimeOffset GetTimestamp(IWorkspaceContext workspace)
    {
        var now = timeProvider.GetUtcNow();
        return workspace is AuthorizedWorkspaceContext
            ? now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond))
            : now;
    }

    private static ArticleResult? ValidateUpdate(
        int expectedRevisionVersion,
        string? title,
        string? contentMarkdown)
    {
        var errors = GetContentErrors(title, contentMarkdown);
        if (expectedRevisionVersion < 1)
        {
            errors["expectedRevisionVersion"] = ["Expected revision version must be positive."];
        }

        return errors.Count == 0
            ? null
            : new ArticleResult(ArticleResultStatus.ValidationFailed, Errors: errors);
    }

    private static ArticleResult? ValidateContent(string? title, string? contentMarkdown)
    {
        var errors = GetContentErrors(title, contentMarkdown);
        return errors.Count == 0
            ? null
            : new ArticleResult(ArticleResultStatus.ValidationFailed, Errors: errors);
    }

    private static Dictionary<string, string[]> GetContentErrors(
        string? title,
        string? contentMarkdown)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var normalizedTitle = title?.Trim();
        if (string.IsNullOrEmpty(normalizedTitle))
        {
            errors["title"] = ["Title is required."];
        }
        else if (normalizedTitle.Length > KnowledgeRevision.MaxTitleLength)
        {
            errors["title"] = [$"Title cannot exceed {KnowledgeRevision.MaxTitleLength} characters."];
        }

        if (contentMarkdown is null)
        {
            errors["contentMarkdown"] = ["Content Markdown is required."];
        }

        return errors;
    }

    private static Article Map(KnowledgeNode node, KnowledgeRevision revision) => new(
        node.Id,
        node.Type,
        node.CreatedAt,
        node.CreatedBy,
        Map(revision))
    {
        WorkspaceId = node.WorkspaceId,
        ParentId = node.ParentId,
        Status = node.Status,
        StructureVersion = node.StructureVersion,
    };

    private static ArticleRevision Map(KnowledgeRevision revision) => new(
        revision.Id,
        revision.Version,
        revision.Title,
        revision.ContentMarkdown,
        revision.CreatedAt,
        revision.CreatedBy);

    private static ArticleResult Conflict(int currentVersion) => new(
        ArticleResultStatus.RevisionConflict,
        CurrentRevisionVersion: currentVersion);

    private sealed record CurrentArticle(
        Guid Id,
        Guid? ParentId,
        DateTimeOffset CreatedAt,
        Guid CreatedBy,
        Guid? CurrentRevisionId,
        int Version,
        KnowledgeNodeStatus Status,
        int StructureVersion);

    private sealed record CursorState(
        int Version,
        string Operation,
        Guid ActorId,
        Guid WorkspaceId,
        Guid? ParentId,
        int PageSize,
        DateTimeOffset CreatedAt,
        Guid Id);

    private sealed record RevisionCursor(
        int Version,
        string Operation,
        Guid ActorId,
        Guid WorkspaceId,
        Guid NodeId,
        int PageSize,
        int BeforeVersion);
}
