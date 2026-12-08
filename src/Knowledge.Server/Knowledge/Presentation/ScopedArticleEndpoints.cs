using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Knowledge.Server.Common;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Knowledge.Features;
using Knowledge.Server.Search.Features;
using Knowledge.Server.Workspaces.Features;
using Knowledge.Server.Workspaces.Presentation;
using Microsoft.AspNetCore.Http.Features;

namespace Knowledge.Server.Knowledge.Presentation;

internal static class ScopedArticleEndpoints
{
    public static void MapScopedArticleEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var workspace = endpoints.MapGroup("/api/workspaces/{workspaceId}");
        workspace.AddEndpointFilter(AuthorizeWorkspaceAsync);
        var articles = workspace.MapGroup("/articles");
        articles.MapGet("/", ListAsync);
        articles.MapPost("/", CreateAsync);
        articles.MapGet("/search", SearchAsync);
        articles.MapGet("/recovery", ListRecoveryAsync);
        articles.MapGet("/{id}", GetAsync);
        articles.MapGet("/{id}/context", GetContextAsync);
        articles.MapGet("/{id}/recovery", GetRecoveryStateAsync);
        articles.MapPut("/{id}/parent", MoveAsync);
        articles.MapPut("/{id}/status", SetStatusAsync);
        articles.MapGet("/{id}/revisions", ListRevisionsAsync);
        articles.MapGet("/{id}/revisions/{revisionId}", GetRevisionAsync);
        articles.MapPost("/{id}/revisions/{revisionId}/restore", RestoreRevisionAsync);
        articles.MapPut("/{id}", UpdateAsync);
        ArticleRelationEndpoints.Map(workspace, articles);
    }

    private static async ValueTask<object?> AuthorizeWorkspaceAsync(
        EndpointFilterInvocationContext invocation,
        EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        var workspaceId = context.Request.RouteValues["workspaceId"]?.ToString();
        if (!ArticleEndpoints.TryParseCanonicalId(workspaceId, out var id))
        {
            return InvalidId(context, "workspaceId", "Workspace");
        }

        var service = context.RequestServices.GetRequiredService<WorkspaceService>();
        var workspace = await service.AuthorizeSelectionAsync(id, context.RequestAborted);
        if (workspace is null)
        {
            return WorkspaceProblems.NotFound(context);
        }

        context.Features.Set(workspace);
        return await next(invocation);
    }

    private static Task<IResult> ListAsync(
        ArticleService service,
        HttpContext context,
        CancellationToken cancellationToken) =>
        ReadListAsync(service, context, includeArchived: false, cancellationToken);

    private static Task<IResult> ListRecoveryAsync(
        ArticleService service,
        HttpContext context,
        CancellationToken cancellationToken) =>
        ReadListAsync(service, context, includeArchived: true, cancellationToken);

    private static async Task<IResult> ReadListAsync(
        ArticleService service,
        HttpContext context,
        bool includeArchived,
        CancellationToken cancellationToken)
    {
        var query = context.Request.Query;
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        Guid? parentId = null;
        if (query.TryGetValue("parentId", out var requestedParent))
        {
            if (requestedParent.Count != 1 || !ArticleEndpoints.TryParseCanonicalId(requestedParent[0], out var parent))
            {
                errors["parentId"] = ["Parent ID must be a canonical lowercase hyphenated UUID."];
            }
            else
            {
                parentId = parent;
            }
        }

        var (pageSize, cursor) = ReadPageQuery(query, errors);
        if (errors.Count != 0)
        {
            return ArticleProblems.Validation(context, errors);
        }

        var workspace = context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>();
        var result = includeArchived
            ? await service.ListRecoveryAsync(workspace, parentId, pageSize, cursor, cancellationToken)
            : await service.ListAsync(workspace, parentId, pageSize, cursor, cancellationToken);
        return result.Status switch
        {
            ArticleResultStatus.Found => Results.Ok(new ArticlePageResponse(
                result.Page!.Items.Select(item => ArticleSummaryResponse.From(item, includeArchived)).ToList(),
                result.Page.NextCursor)),
            ArticleResultStatus.NotFound => ArticleProblems.NotFound(context),
            ArticleResultStatus.ValidationFailed => ArticleProblems.Validation(context, result.Errors!),
            _ => throw ArticleEndpoints.UnexpectedStatus(result.Status),
        };
    }

    private static async Task<IResult> SearchAsync(
        ArticleSearchService service,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var query = context.Request.Query;
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var terms = query["q"];
        if (terms.Count > 1)
        {
            errors["q"] = ["Search query must be supplied once."];
        }

        var (pageSize, cursor) = ReadPageQuery(query, errors);
        if (errors.Count != 0)
        {
            return ArticleProblems.Validation(context, errors);
        }

        var result = await service.SearchAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(),
            terms.Count == 1 ? terms[0] : null,
            pageSize,
            cursor,
            cancellationToken);
        return result.Errors is null
            ? Results.Ok(result.Page)
            : ArticleProblems.Validation(context, result.Errors);
    }

    private static async Task<IResult> CreateAsync(
        ScopedCreateArticleRequest request,
        ArticleService service,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        Guid? parentId = null;
        if (request.ParentId.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            if (request.ParentId.ValueKind != JsonValueKind.String ||
                !ArticleEndpoints.TryParseCanonicalId(request.ParentId.GetString(), out var parent))
            {
                return InvalidId(context, "parentId", "Parent");
            }

            parentId = parent;
        }

        var result = await service.CreateAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(),
            request.Title,
            request.ContentMarkdown,
            parentId,
            cancellationToken);
        return result.Status switch
        {
            ArticleResultStatus.Created => Results.Created(
                $"/api/workspaces/{result.Article!.WorkspaceId:D}/articles/{result.Article.Id:D}",
                ScopedArticleResponse.From(result.Article)),
            ArticleResultStatus.NotFound => ArticleProblems.NotFound(context),
            ArticleResultStatus.ValidationFailed => ArticleProblems.Validation(context, result.Errors!),
            _ => throw ArticleEndpoints.UnexpectedStatus(result.Status),
        };
    }

    private static async Task<IResult> GetAsync(
        string id,
        ArticleService service,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!ArticleEndpoints.TryParseCanonicalId(id, out var articleId))
        {
            return InvalidId(context, "id", "Article");
        }

        var result = await service.GetAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(), articleId, cancellationToken);
        return result.Status switch
        {
            ArticleResultStatus.Found => Results.Ok(ScopedArticleResponse.From(result.Article!)),
            ArticleResultStatus.NotFound => ArticleProblems.NotFound(context),
            _ => throw ArticleEndpoints.UnexpectedStatus(result.Status),
        };
    }

    private static async Task<IResult> UpdateAsync(
        string id,
        ScopedUpdateArticleRequest request,
        ArticleService service,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!ArticleEndpoints.TryParseCanonicalId(id, out var articleId))
        {
            return InvalidId(context, "id", "Article");
        }

        if (request.ParentId.ValueKind != JsonValueKind.Undefined)
        {
            return ArticleProblems.Validation(context, new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["parentId"] = ["Use the Article parent route to move an Article."],
            });
        }

        var result = await service.UpdateAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(),
            articleId,
            request.ExpectedRevisionVersion,
            request.Title,
            request.ContentMarkdown,
            cancellationToken);
        return RevisionWriteResponse(context, result);
    }

    private static IResult RevisionWriteResponse(HttpContext context, ArticleResult result) =>
        result.Status switch
        {
            ArticleResultStatus.Updated => Results.Ok(ScopedArticleResponse.From(result.Article!)),
            ArticleResultStatus.NotFound => ArticleProblems.NotFound(context),
            ArticleResultStatus.RevisionNotFound => ArticleProblems.RevisionNotFound(context),
            ArticleResultStatus.ValidationFailed => ArticleProblems.Validation(context, result.Errors!),
            ArticleResultStatus.RevisionConflict => ArticleProblems.RevisionConflict(
                context, result.CurrentRevisionVersion!.Value),
            _ => throw ArticleEndpoints.UnexpectedStatus(result.Status),
        };

    private static async Task<IResult> ListRevisionsAsync(
        string id,
        ArticleService service,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!ArticleEndpoints.TryParseCanonicalId(id, out var articleId))
        {
            return InvalidId(context, "id", "Article");
        }

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var (pageSize, cursor) = ReadPageQuery(context.Request.Query, errors);
        if (errors.Count != 0)
        {
            return ArticleProblems.Validation(context, errors);
        }

        var result = await service.ListRevisionsAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(),
            articleId, pageSize, cursor, cancellationToken);
        return result.Status switch
        {
            ArticleResultStatus.Found => Results.Ok(new ArticleRevisionPageResponse(
                result.Page!.Items.Select(ArticleRevisionResponse.From).ToArray(), result.Page.NextCursor)),
            ArticleResultStatus.NotFound => ArticleProblems.NotFound(context),
            ArticleResultStatus.ValidationFailed => ArticleProblems.Validation(context, result.Errors!),
            _ => throw ArticleEndpoints.UnexpectedStatus(result.Status),
        };
    }

    private static async Task<IResult> GetRevisionAsync(
        string id,
        string revisionId,
        ArticleService service,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!ArticleEndpoints.TryParseCanonicalId(id, out var articleId))
        {
            return InvalidId(context, "id", "Article");
        }

        if (!ArticleEndpoints.TryParseCanonicalId(revisionId, out var revision))
        {
            return InvalidId(context, "revisionId", "Revision");
        }

        var result = await service.GetRevisionAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(), articleId, revision, cancellationToken);
        return result is null ? ArticleProblems.RevisionNotFound(context) : Results.Ok(ArticleRevisionResponse.From(result));
    }

    private static async Task<IResult> RestoreRevisionAsync(
        string id,
        string revisionId,
        RestoreRevisionRequest request,
        ArticleService service,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!ArticleEndpoints.TryParseCanonicalId(id, out var articleId))
        {
            return InvalidId(context, "id", "Article");
        }

        if (!ArticleEndpoints.TryParseCanonicalId(revisionId, out var revision))
        {
            return InvalidId(context, "revisionId", "Revision");
        }

        var result = await service.RestoreRevisionAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(),
            articleId, revision, request.ExpectedRevisionVersion, cancellationToken);
        return RevisionWriteResponse(context, result);
    }

    private static async Task<IResult> GetContextAsync(
        string id,
        ArticleHierarchyService service,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!ArticleEndpoints.TryParseCanonicalId(id, out var articleId))
        {
            return InvalidId(context, "id", "Article");
        }

        var path = await service.GetContextAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(), articleId, cancellationToken);
        return path is null ? ArticleProblems.NotFound(context) : Results.Ok(path);
    }

    private static async Task<IResult> MoveAsync(
        string id,
        ScopedMoveArticleRequest request,
        ArticleHierarchyService service,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!ArticleEndpoints.TryParseCanonicalId(id, out var articleId))
        {
            return InvalidId(context, "id", "Article");
        }

        Guid? parentId = null;
        if (request.ParentId.ValueKind != JsonValueKind.Null)
        {
            if (request.ParentId.ValueKind != JsonValueKind.String ||
                !ArticleEndpoints.TryParseCanonicalId(request.ParentId.GetString(), out var parent))
            {
                return ArticleProblems.Validation(context, new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["parentId"] = ["Parent ID must be a canonical lowercase hyphenated UUID or explicit null."],
                });
            }

            parentId = parent;
        }

        var result = await service.MoveAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(),
            articleId, parentId, request.ExpectedStructureVersion, cancellationToken);
        return StructureResponse(context, result);
    }

    private static async Task<IResult> GetRecoveryStateAsync(
        string id,
        ArticleHierarchyService service,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!ArticleEndpoints.TryParseCanonicalId(id, out var articleId))
        {
            return InvalidId(context, "id", "Article");
        }

        var recovery = await service.GetRecoveryStateAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(), articleId, cancellationToken);
        return recovery is null ? ArticleProblems.NotFound(context) : Results.Ok(recovery);
    }

    private static async Task<IResult> SetStatusAsync(
        string id,
        ScopedStatusArticleRequest request,
        ArticleHierarchyService service,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!ArticleEndpoints.TryParseCanonicalId(id, out var articleId))
        {
            return InvalidId(context, "id", "Article");
        }

        if (request.Status is not ("active" or "archived"))
        {
            return ArticleProblems.Validation(context, new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["status"] = ["Status must be active or archived."],
            });
        }

        var status = request.Status == "archived" ? KnowledgeNodeStatus.Archived : KnowledgeNodeStatus.Active;
        var result = await service.SetStatusAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(),
            articleId, status, request.ExpectedStructureVersion, cancellationToken);
        return StructureResponse(context, result);
    }

    private static IResult StructureResponse(HttpContext context, ArticleStructureResult result) =>
        result.Status switch
        {
            ArticleStructureResultStatus.Success => Results.Ok(result.Article),
            ArticleStructureResultStatus.NotFound => ArticleProblems.NotFound(context),
            ArticleStructureResultStatus.ValidationFailed => ArticleProblems.Validation(context, result.Errors!),
            ArticleStructureResultStatus.StructureConflict => ArticleProblems.StructureConflict(
                context, result.CurrentStructureVersion!.Value),
            ArticleStructureResultStatus.HierarchyConflict => ArticleProblems.HierarchyConflict(context),
            ArticleStructureResultStatus.Archived => ArticleProblems.Archived(context),
            _ => throw new InvalidOperationException($"Unexpected Article structure result: {result.Status}."),
        };

    internal static IResult InvalidId(HttpContext context, string field, string name) =>
        ArticleProblems.Validation(context, new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [field] = [$"{name} ID must be a canonical lowercase hyphenated UUID."],
        });

    private static (int PageSize, string? Cursor) ReadPageQuery(
        IQueryCollection query, Dictionary<string, string[]> errors)
    {
        var pageSize = KeysetPagination.DefaultPageSize;
        if (query.TryGetValue("pageSize", out var requestedSize) &&
            (requestedSize.Count != 1 ||
             !int.TryParse(requestedSize[0], NumberStyles.None, CultureInfo.InvariantCulture, out pageSize)))
        {
            errors["pageSize"] = ["Page size must be an integer between 1 and 100."];
        }

        string? cursor = null;
        if (query.TryGetValue("cursor", out var requestedCursor))
        {
            if (requestedCursor.Count != 1)
            {
                errors["cursor"] = ["Cursor must be supplied once."];
            }
            else
            {
                cursor = requestedCursor[0];
            }
        }

        return (pageSize, cursor);
    }

    private sealed record ScopedCreateArticleRequest(string? Title, string? ContentMarkdown, JsonElement ParentId);

    private sealed record ScopedUpdateArticleRequest(
        int ExpectedRevisionVersion, string? Title, string? ContentMarkdown, JsonElement ParentId);

    private sealed record ScopedMoveArticleRequest(int ExpectedStructureVersion, JsonElement ParentId);

    private sealed record ScopedStatusArticleRequest(int ExpectedStructureVersion, string? Status);

    private sealed record RestoreRevisionRequest(int ExpectedRevisionVersion);

    private sealed record ArticleRevisionPageResponse(IReadOnlyList<ArticleRevisionResponse> Items, string? NextCursor);

    private sealed record ArticleSummaryResponse(
        Guid Id,
        Guid WorkspaceId,
        Guid? ParentId,
        string Type,
        string Title,
        DateTime CreatedAt,
        Guid CurrentRevisionId,
        int CurrentRevisionVersion,
        bool HasChildren,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Status,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EffectiveStatus,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? StructureVersion)
    {
        public static ArticleSummaryResponse From(ArticleSummary summary, bool includeArchived) => new(
            summary.Id, summary.WorkspaceId, summary.ParentId, "article", summary.Title, summary.CreatedAt.UtcDateTime,
            summary.CurrentRevisionId, summary.CurrentRevisionVersion, summary.HasChildren,
            includeArchived ? summary.Status : null, includeArchived ? summary.EffectiveStatus : null,
            includeArchived ? summary.StructureVersion : null);
    }

    private sealed record ArticlePageResponse(IReadOnlyList<ArticleSummaryResponse> Items, string? NextCursor);
}
