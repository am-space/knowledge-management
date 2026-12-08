using System.ComponentModel;
using Knowledge.Server.Common;
using Knowledge.Server.Knowledge.Features;
using Knowledge.Server.Search.Features;
using Knowledge.Server.Workspaces.Features;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Knowledge.Server.Knowledge.Presentation.Mcp;

[McpServerToolType]
internal sealed class ArticleTools(
    ArticleService articles,
    ArticleSearchService search,
    ArticleHierarchyService hierarchy,
    ArticleRelationService relations,
    WorkspaceService workspaces,
    ITrustedActorContext actor,
    LocalMcpWorkspace selection,
    ILogger<ArticleTools> logger)
{
    [McpServerTool(Name = "create_knowledge", OpenWorld = false, Destructive = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ScopedArticleResponse))]
    [Description("Create a root or child Article in the local server's selected workspace and return its initial revision.")]
    public Task<CallToolResult> CreateAsync(
        [Description("Article title.")] string title,
        [Description("Exact Markdown source. An empty string is allowed.")] string contentMarkdown,
        CancellationToken cancellationToken,
        [Description("Parent Article ID as a lowercase hyphenated UUID. Omit or pass null for a root.")] string? parentId = null)
    {
        Guid? parent = null;
        if (parentId is not null)
        {
            if (!ArticleEndpoints.TryParseCanonicalId(parentId, out var parsed))
            {
                return Task.FromResult(McpToolResults.Validation("parentId", "Parent ID must be a canonical lowercase hyphenated UUID."));
            }

            parent = parsed;
        }

        return InWorkspaceAsync(
            (workspace, token) => articles.CreateAsync(workspace, title, contentMarkdown, parent, token),
            ArticleResponse, cancellationToken);
    }

    [McpServerTool(Name = "get_knowledge", OpenWorld = false, ReadOnly = true,
        UseStructuredContent = true, OutputSchemaType = typeof(ScopedArticleResponse))]
    [Description("Read an Article and its exact current Markdown in the local server's selected workspace.")]
    public Task<CallToolResult> GetAsync(
        [Description("Article ID as a lowercase hyphenated UUID.")] string id,
        CancellationToken cancellationToken) =>
        ForArticleAsync(id, articles.GetAsync, ArticleResponse, cancellationToken);

    [McpServerTool(Name = "update_knowledge", OpenWorld = false, Destructive = false, Idempotent = true,
        UseStructuredContent = true, OutputSchemaType = typeof(ScopedArticleResponse))]
    [Description("Append a revision to an Article in the selected workspace. A stale expected version returns a conflict.")]
    public Task<CallToolResult> UpdateAsync(
        [Description("Article ID as a lowercase hyphenated UUID.")] string id,
        [Description("Positive version number of the revision read before editing.")] int expectedRevisionVersion,
        [Description("New Article title.")] string title,
        [Description("Exact new Markdown source. An empty string is allowed.")] string contentMarkdown,
        CancellationToken cancellationToken) =>
        ForArticleAsync(id, (workspace, articleId, token) =>
            articles.UpdateAsync(workspace, articleId, expectedRevisionVersion, title, contentMarkdown, token),
            ArticleResponse, cancellationToken);

    [McpServerTool(Name = "search_knowledge", OpenWorld = false, ReadOnly = true,
        UseStructuredContent = true, OutputSchemaType = typeof(ArticleSearchPage))]
    [Description("Search current Article titles and Markdown in the selected workspace. Results include excerpts and exact revision IDs.")]
    public Task<CallToolResult> SearchAsync(
        [Description("Search words or numbers, up to 200 characters.")] string q,
        CancellationToken cancellationToken,
        [Description("Maximum items to return, from 1 to 100.")] int pageSize = KeysetPagination.DefaultPageSize,
        [Description("Continuation returned for this search and page size.")] string? cursor = null) =>
        InWorkspaceAsync((workspace, token) => search.SearchAsync(workspace, q, pageSize, cursor, token),
            result => result.Errors is null
                ? McpToolResults.Success(result.Page!)
                : McpToolResults.Validation(result.Errors),
            cancellationToken);

    [McpServerTool(Name = "get_context", OpenWorld = false, ReadOnly = true,
        UseStructuredContent = true, OutputSchemaType = typeof(ArticleContext))]
    [Description("Read an Article's structural metadata and up to 100 ancestors, ordered toward its parent.")]
    public Task<CallToolResult> GetContextAsync(
        [Description("Article ID as a lowercase hyphenated UUID.")] string id,
        CancellationToken cancellationToken) =>
        ForArticleAsync(id, hierarchy.GetContextAsync,
            result => result is null ? ArticleNotFound() : McpToolResults.Success(result), cancellationToken);

    [McpServerTool(Name = "link_knowledge", OpenWorld = false, Destructive = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ArticleRelation))]
    [Description("Create a typed relation between two active Articles in the selected workspace.")]
    public Task<CallToolResult> LinkAsync(
        [Description("Source Article ID as a lowercase hyphenated UUID.")] string id,
        [Description("Target Article ID as a lowercase hyphenated UUID.")] string targetId,
        [Description("One of relates_to (symmetric), depends_on, or supersedes.")] string type,
        CancellationToken cancellationToken)
    {
        if (!ArticleEndpoints.TryParseCanonicalId(id, out var source))
        {
            return Task.FromResult(InvalidArticleId());
        }

        if (!ArticleEndpoints.TryParseCanonicalId(targetId, out var target))
        {
            return Task.FromResult(McpToolResults.Validation(
                "targetId", "Target Article ID must be a canonical lowercase hyphenated UUID."));
        }

        return InWorkspaceAsync((workspace, token) => relations.CreateAsync(workspace, source, target, type, token),
            result => result.Status == ArticleRelationResultStatus.Success
                ? McpToolResults.Success(result.Relation!)
                : RelationProblem(result),
            cancellationToken);
    }

    [McpServerTool(Name = "get_related_knowledge", OpenWorld = false, ReadOnly = true,
        UseStructuredContent = true, OutputSchemaType = typeof(ArticleRelationPage))]
    [Description("List an Article's visible incoming, outgoing, and undirected relations in the selected workspace.")]
    public Task<CallToolResult> GetRelatedAsync(
        [Description("Article ID as a lowercase hyphenated UUID.")] string id,
        CancellationToken cancellationToken,
        [Description("Maximum items to return, from 1 to 100.")] int pageSize = KeysetPagination.DefaultPageSize,
        [Description("Continuation returned for this Article's relation list and page size.")] string? cursor = null) =>
        ForArticleAsync(id, (workspace, articleId, token) => relations.ListAsync(workspace, articleId, pageSize, cursor, token),
            result => result.Status == ArticleRelationResultStatus.Success
                ? McpToolResults.Success(result.Page!)
                : RelationProblem(result),
            cancellationToken);

    [McpServerTool(Name = "get_history", OpenWorld = false, ReadOnly = true,
        UseStructuredContent = true, OutputSchemaType = typeof(ArticleRevisionPageResponse))]
    [Description("Read an Article's immutable revisions with their exact Markdown, newest version first, in the selected workspace.")]
    public Task<CallToolResult> GetHistoryAsync(
        [Description("Article ID as a lowercase hyphenated UUID.")] string id,
        CancellationToken cancellationToken,
        [Description("Maximum items to return, from 1 to 100.")] int pageSize = KeysetPagination.DefaultPageSize,
        [Description("Continuation returned for this Article's history and page size.")] string? cursor = null) =>
        ForArticleAsync(id, (workspace, articleId, token) =>
                articles.ListRevisionsAsync(workspace, articleId, pageSize, cursor, token),
            result => result.Status switch
            {
                ArticleResultStatus.Found => McpToolResults.Success(ArticleRevisionPageResponse.From(result.Page!)),
                ArticleResultStatus.ValidationFailed => McpToolResults.Validation(result.Errors!),
                ArticleResultStatus.NotFound => ArticleNotFound(),
                _ => throw ArticleEndpoints.UnexpectedStatus(result.Status),
            },
            cancellationToken);

    private Task<CallToolResult> ForArticleAsync<TResult>(
        string id,
        Func<AuthorizedWorkspaceContext, Guid, CancellationToken, Task<TResult>> operation,
        Func<TResult, CallToolResult> respond,
        CancellationToken cancellationToken) =>
        ArticleEndpoints.TryParseCanonicalId(id, out var articleId)
            ? InWorkspaceAsync((workspace, token) => operation(workspace, articleId, token), respond, cancellationToken)
            : Task.FromResult(InvalidArticleId());

    private async Task<CallToolResult> InWorkspaceAsync<TResult>(
        Func<AuthorizedWorkspaceContext, CancellationToken, Task<TResult>> operation,
        Func<TResult, CallToolResult> respond,
        CancellationToken cancellationToken)
    {
        try
        {
            var workspace = await workspaces.AuthorizeSelectionAsync(
                selection.Id ?? actor.DefaultWorkspaceId, cancellationToken);
            if (workspace is null)
            {
                return McpToolResults.Error("workspace-not-found", "Workspace not found.");
            }

            return respond(await operation(workspace, cancellationToken));
        }
        catch (WorkspaceAccessDeniedException)
        {
            return McpToolResults.Error("workspace-access-denied", "The active workspace could not be resolved.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError("An unexpected error occurred while processing an MCP tool call. ErrorType: {ErrorType}.",
                exception.GetType().Name);
            return McpToolResults.Error("unexpected", "An unexpected error occurred.");
        }
    }

    private static CallToolResult ArticleResponse(ArticleResult result) =>
        result.Status switch
        {
            ArticleResultStatus.Created or ArticleResultStatus.Found or ArticleResultStatus.Updated =>
                McpToolResults.Success(ScopedArticleResponse.From(result.Article!)),
            ArticleResultStatus.ValidationFailed => McpToolResults.Validation(result.Errors!),
            ArticleResultStatus.NotFound => ArticleNotFound(),
            ArticleResultStatus.RevisionConflict => McpToolResults.RevisionConflict(result.CurrentRevisionVersion!.Value),
            _ => throw ArticleEndpoints.UnexpectedStatus(result.Status),
        };

    private static CallToolResult RelationProblem(ArticleRelationResult result) =>
        result.Status switch
        {
            ArticleRelationResultStatus.ValidationFailed => McpToolResults.Validation(result.Errors!),
            ArticleRelationResultStatus.ArticleNotFound => ArticleNotFound(),
            ArticleRelationResultStatus.Archived => McpToolResults.Error(
                "article-archived", "The operation is blocked by an archived Article."),
            ArticleRelationResultStatus.Duplicate => McpToolResults.RelationConflict("duplicate"),
            ArticleRelationResultStatus.Cycle => McpToolResults.RelationConflict("cycle"),
            _ => throw new InvalidOperationException($"Unexpected Article relation result: {result.Status}."),
        };

    private static CallToolResult ArticleNotFound() => McpToolResults.Error("article-not-found", "Article not found.");

    private static CallToolResult InvalidArticleId() =>
        McpToolResults.Validation("id", "Article ID must be a canonical lowercase hyphenated UUID.");
}
