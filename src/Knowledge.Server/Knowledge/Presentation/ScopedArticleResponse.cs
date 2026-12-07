using Knowledge.Server.Knowledge.Features;

namespace Knowledge.Server.Knowledge.Presentation;

internal sealed record ScopedArticleResponse(
    Guid Id,
    Guid WorkspaceId,
    Guid? ParentId,
    string Status,
    int StructureVersion,
    string Type,
    DateTime CreatedAt,
    Guid CreatedBy,
    ArticleRevisionResponse CurrentRevision)
{
    public static ScopedArticleResponse From(Article article) => new(
        article.Id, article.WorkspaceId, article.ParentId, article.Status.ToString().ToLowerInvariant(),
        article.StructureVersion, "article", article.CreatedAt.UtcDateTime,
        article.CreatedBy, ArticleRevisionResponse.From(article.CurrentRevision));
}
