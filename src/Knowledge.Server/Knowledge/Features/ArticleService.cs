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
        if (parentId is Guid selectedParent && !await Articles(workspace)
            .AnyAsync(node => node.Id == selectedParent && node.CurrentRevisionId != null, cancellationToken))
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

    public async Task<ArticlePageResult> ListAsync(
        AuthorizedWorkspaceContext workspace,
        Guid? parentId = null,
        int pageSize = KeysetPagination.DefaultPageSize,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (pageSize is < 1 or > KeysetPagination.MaximumPageSize)
        {
            errors["pageSize"] = ["Page size must be between 1 and 100."];
        }

        var continuation = cursor is null ? null : KeysetPagination.Decode<CursorState>(cursor);
        if (cursor is not null &&
            (continuation is not { Version: 1, Operation: "articles" } ||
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

        if (parentId is Guid selectedParent && !await Articles(workspace)
            .AnyAsync(node => node.Id == selectedParent && node.CurrentRevisionId != null, cancellationToken))
        {
            return new ArticlePageResult(ArticleResultStatus.NotFound);
        }

        var items = await ArticleListing.ReadAsync(
            dbContext,
            workspace.WorkspaceId,
            parentId,
            pageSize + 1,
            continuation?.CreatedAt,
            continuation?.Id,
            cancellationToken);

        string? nextCursor = null;
        if (items.Count > pageSize)
        {
            items.RemoveAt(pageSize);
            var last = items[^1];
            nextCursor = KeysetPagination.Encode(new CursorState(
                1, "articles", workspace.ActorId, workspace.WorkspaceId, parentId, pageSize, last.CreatedAt, last.Id));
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

    public Task<ArticleRevision?> GetRevisionAsync(
        AuthorizedWorkspaceContext workspace,
        Guid nodeId,
        Guid revisionId,
        CancellationToken cancellationToken = default)
    {
        var articles = Articles(workspace);
        return dbContext.KnowledgeRevisions.AsNoTracking()
            .Where(revision => revision.WorkspaceId == workspace.WorkspaceId &&
                revision.NodeId == nodeId && revision.Id == revisionId &&
                articles.Any(node => node.Id == revision.NodeId && node.CurrentRevisionId != null))
            .Select(revision => new ArticleRevision(
                revision.Id, revision.Version, revision.Title, revision.ContentMarkdown,
                revision.CreatedAt, revision.CreatedBy))
            .SingleOrDefaultAsync(cancellationToken);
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

    private async Task<ArticleResult> UpdateAsync(
        IWorkspaceContext workspace,
        Guid nodeId,
        int expectedRevisionVersion,
        string? title,
        string? contentMarkdown,
        CancellationToken cancellationToken)
    {
        var validation = ValidateUpdate(expectedRevisionVersion, title, contentMarkdown);
        if (validation is not null)
        {
            return validation;
        }

        await using var transaction = await WorkspaceWriteTransaction.BeginAsync(
            dbContext, workspace.WorkspaceId, cancellationToken);
        var current = await Articles(workspace)
            .AsNoTracking()
            .Where(node => node.Id == nodeId)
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

            var updated = await Articles(workspace)
                .Where(node =>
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
        await Articles(workspace)
            .AsNoTracking()
            .Where(node => node.Id == nodeId && node.CurrentRevision != null)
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
        var version = await Articles(workspace)
            .AsNoTracking()
            .Where(node => node.Id == nodeId)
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

    private IQueryable<KnowledgeNode> Articles(IWorkspaceContext workspace)
    {
        var workspaceId = workspace.WorkspaceId;
        var articles = dbContext.KnowledgeNodes.Where(node =>
            node.WorkspaceId == workspaceId && node.Type == KnowledgeNodeType.Article);
        return workspace is AuthorizedWorkspaceContext
            ? articles.Where(node => node.Status == KnowledgeNodeStatus.Active)
            : articles;
    }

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
}
