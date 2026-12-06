using System.Globalization;
using System.Text.Json;
using Knowledge.Server.Common;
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
        var articles = endpoints.MapGroup("/api/workspaces/{workspaceId}/articles");
        articles.AddEndpointFilter(AuthorizeWorkspaceAsync);
        articles.MapGet("/", ListAsync);
        articles.MapPost("/", CreateAsync);
        articles.MapGet("/search", SearchAsync);
        articles.MapGet("/{id}", GetAsync);
        articles.MapGet("/{id}/revisions/{revisionId}", GetRevisionAsync);
        articles.MapPut("/{id}", UpdateAsync);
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

    private static async Task<IResult> ListAsync(
        ArticleService service,
        HttpContext context,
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

        if (errors.Count != 0)
        {
            return ArticleProblems.Validation(context, errors);
        }

        var result = await service.ListAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(),
            parentId,
            pageSize,
            cursor,
            cancellationToken);
        return result.Status switch
        {
            ArticleResultStatus.Found => Results.Ok(new ArticlePageResponse(
                result.Page!.Items.Select(ArticleSummaryResponse.From).ToList(),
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

        var pageSize = KeysetPagination.DefaultPageSize;
        if (query.TryGetValue("pageSize", out var requestedSize) &&
            (requestedSize.Count != 1 ||
             !int.TryParse(requestedSize[0], NumberStyles.None, CultureInfo.InvariantCulture, out pageSize)))
        {
            errors["pageSize"] = ["Page size must be an integer between 1 and 100."];
        }

        var cursor = query["cursor"];
        if (cursor.Count > 1)
        {
            errors["cursor"] = ["Cursor must be supplied once."];
        }

        if (errors.Count != 0)
        {
            return ArticleProblems.Validation(context, errors);
        }

        var result = await service.SearchAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(),
            terms.Count == 1 ? terms[0] : null,
            pageSize,
            cursor.Count == 1 ? cursor[0] : null,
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
                ["parentId"] = ["An Article's parent can only be set at creation."],
            });
        }

        var result = await service.UpdateAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(),
            articleId,
            request.ExpectedRevisionVersion,
            request.Title,
            request.ContentMarkdown,
            cancellationToken);
        return result.Status switch
        {
            ArticleResultStatus.Updated => Results.Ok(ScopedArticleResponse.From(result.Article!)),
            ArticleResultStatus.NotFound => ArticleProblems.NotFound(context),
            ArticleResultStatus.ValidationFailed => ArticleProblems.Validation(context, result.Errors!),
            ArticleResultStatus.RevisionConflict => ArticleProblems.RevisionConflict(
                context, result.CurrentRevisionVersion!.Value),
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

    private static IResult InvalidId(HttpContext context, string field, string name) =>
        ArticleProblems.Validation(context, new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [field] = [$"{name} ID must be a canonical lowercase hyphenated UUID."],
        });

    private sealed record ScopedCreateArticleRequest(string? Title, string? ContentMarkdown, JsonElement ParentId);

    private sealed record ScopedUpdateArticleRequest(
        int ExpectedRevisionVersion, string? Title, string? ContentMarkdown, JsonElement ParentId);

    private sealed record ArticleSummaryResponse(
        Guid Id,
        Guid WorkspaceId,
        Guid? ParentId,
        string Type,
        string Title,
        DateTime CreatedAt,
        Guid CurrentRevisionId,
        int CurrentRevisionVersion,
        bool HasChildren)
    {
        public static ArticleSummaryResponse From(ArticleSummary summary) => new(
            summary.Id, summary.WorkspaceId, summary.ParentId, "article", summary.Title, summary.CreatedAt.UtcDateTime,
            summary.CurrentRevisionId, summary.CurrentRevisionVersion, summary.HasChildren);
    }

    private sealed record ArticlePageResponse(IReadOnlyList<ArticleSummaryResponse> Items, string? NextCursor);
}
