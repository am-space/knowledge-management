using System.ComponentModel;
using Knowledge.Server.Knowledge.Features;
using Knowledge.Server.Workspaces.Features;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Knowledge.Server.Knowledge.Presentation.Mcp;

[McpServerToolType]
internal sealed class ArticleTools(
    ArticleService articles,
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
            (workspace, token) => articles.CreateAsync(workspace, title, contentMarkdown, parent, token), cancellationToken);
    }

    [McpServerTool(Name = "get_knowledge", OpenWorld = false, ReadOnly = true,
        UseStructuredContent = true, OutputSchemaType = typeof(ScopedArticleResponse))]
    [Description("Read an Article and its exact current Markdown in the local server's selected workspace.")]
    public Task<CallToolResult> GetAsync(
        [Description("Article ID as a lowercase hyphenated UUID.")] string id,
        CancellationToken cancellationToken) =>
        ArticleEndpoints.TryParseCanonicalId(id, out var articleId)
            ? InWorkspaceAsync((workspace, token) => articles.GetAsync(workspace, articleId, token), cancellationToken)
            : Task.FromResult(InvalidArticleId());

    [McpServerTool(Name = "update_knowledge", OpenWorld = false, Destructive = false, Idempotent = true,
        UseStructuredContent = true, OutputSchemaType = typeof(ScopedArticleResponse))]
    [Description("Append a revision to an Article in the selected workspace. A stale expected version returns a conflict.")]
    public Task<CallToolResult> UpdateAsync(
        [Description("Article ID as a lowercase hyphenated UUID.")] string id,
        [Description("Positive version number of the revision read before editing.")] int expectedRevisionVersion,
        [Description("New Article title.")] string title,
        [Description("Exact new Markdown source. An empty string is allowed.")] string contentMarkdown,
        CancellationToken cancellationToken) =>
        ArticleEndpoints.TryParseCanonicalId(id, out var articleId)
            ? InWorkspaceAsync((workspace, token) =>
                articles.UpdateAsync(workspace, articleId, expectedRevisionVersion, title, contentMarkdown, token), cancellationToken)
            : Task.FromResult(InvalidArticleId());

    private async Task<CallToolResult> InWorkspaceAsync(
        Func<AuthorizedWorkspaceContext, CancellationToken, Task<ArticleResult>> operation,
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

            var result = await operation(workspace, cancellationToken);
            return result.Status switch
            {
                ArticleResultStatus.Created or ArticleResultStatus.Found or ArticleResultStatus.Updated =>
                    McpToolResults.Success(ScopedArticleResponse.From(result.Article!)),
                ArticleResultStatus.ValidationFailed => McpToolResults.Validation(result.Errors!),
                ArticleResultStatus.NotFound => McpToolResults.Error("article-not-found", "Article not found."),
                ArticleResultStatus.RevisionConflict => McpToolResults.RevisionConflict(result.CurrentRevisionVersion!.Value),
                _ => throw ArticleEndpoints.UnexpectedStatus(result.Status),
            };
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

    private static CallToolResult InvalidArticleId() =>
        McpToolResults.Validation("id", "Article ID must be a canonical lowercase hyphenated UUID.");
}
