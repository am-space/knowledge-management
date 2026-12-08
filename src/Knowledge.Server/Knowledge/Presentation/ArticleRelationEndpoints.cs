using System.Globalization;
using Knowledge.Server.Common;
using Knowledge.Server.Knowledge.Features;
using Knowledge.Server.Workspaces.Features;
using Microsoft.AspNetCore.Http.Features;

namespace Knowledge.Server.Knowledge.Presentation;

internal static class ArticleRelationEndpoints
{
    public static void Map(RouteGroupBuilder workspace, RouteGroupBuilder articles)
    {
        articles.MapGet("/{id}/relations", ListAsync);
        articles.MapPost("/{id}/relations", CreateAsync);
        workspace.MapDelete("/relations/{relationId}", RemoveAsync);
    }

    private static async Task<IResult> ListAsync(
        string id, ArticleRelationService service, HttpContext context, CancellationToken cancellationToken)
    {
        if (!ArticleEndpoints.TryParseCanonicalId(id, out var articleId))
        {
            return ScopedArticleEndpoints.InvalidId(context, "id", "Article");
        }

        var query = context.Request.Query;
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var pageSize = KeysetPagination.DefaultPageSize;
        if (query.TryGetValue("pageSize", out var requestedSize) && (requestedSize.Count != 1 ||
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

        var result = await service.ListAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(),
            articleId, pageSize, cursor.Count == 1 ? cursor[0] : null, cancellationToken);
        return result.Status == ArticleRelationResultStatus.Success
            ? Results.Ok(result.Page)
            : Problem(context, result.Status, result.Errors);
    }

    private static async Task<IResult> CreateAsync(
        string id, CreateRelationRequest request, ArticleRelationService service, HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!ArticleEndpoints.TryParseCanonicalId(id, out var articleId))
        {
            return ScopedArticleEndpoints.InvalidId(context, "id", "Article");
        }

        if (!ArticleEndpoints.TryParseCanonicalId(request.TargetId, out var targetId))
        {
            return ScopedArticleEndpoints.InvalidId(context, "targetId", "Target Article");
        }

        var result = await service.CreateAsync(context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(),
            articleId, targetId, request.Type, cancellationToken);
        return result.Status == ArticleRelationResultStatus.Success
            ? Results.Created($"/api/workspaces/{result.Relation!.WorkspaceId:D}/relations/{result.Relation.Id:D}", result.Relation)
            : Problem(context, result.Status, result.Errors);
    }

    private static async Task<IResult> RemoveAsync(
        string relationId, ArticleRelationService service, HttpContext context, CancellationToken cancellationToken)
    {
        if (!ArticleEndpoints.TryParseCanonicalId(relationId, out var id))
        {
            return ScopedArticleEndpoints.InvalidId(context, "relationId", "Relation");
        }

        var status = await service.RemoveAsync(
            context.Features.GetRequiredFeature<AuthorizedWorkspaceContext>(), id, cancellationToken);
        return status == ArticleRelationResultStatus.Success ? Results.NoContent() : Problem(context, status);
    }

    private static IResult Problem(HttpContext context, ArticleRelationResultStatus status,
        IReadOnlyDictionary<string, string[]>? errors = null) =>
        status switch
        {
            ArticleRelationResultStatus.ArticleNotFound => ArticleProblems.NotFound(context),
            ArticleRelationResultStatus.RelationNotFound => ArticleProblems.RelationNotFound(context),
            ArticleRelationResultStatus.ValidationFailed => ArticleProblems.Validation(context, errors!),
            ArticleRelationResultStatus.Archived => ArticleProblems.Archived(context),
            ArticleRelationResultStatus.Duplicate => ArticleProblems.RelationConflict(context, "duplicate"),
            ArticleRelationResultStatus.Cycle => ArticleProblems.RelationConflict(context, "cycle"),
            _ => throw new InvalidOperationException($"Unexpected Article relation result: {status}."),
        };

    private sealed record CreateRelationRequest(string? TargetId, string? Type);
}
