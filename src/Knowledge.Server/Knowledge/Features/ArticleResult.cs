namespace Knowledge.Server.Knowledge.Features;

public enum ArticleResultStatus
{
    Created,
    Found,
    Updated,
    ValidationFailed,
    NotFound,
    RevisionConflict,
    RevisionNotFound,
}

public sealed record ArticleResult(
    ArticleResultStatus Status,
    Article? Article = null,
    IReadOnlyDictionary<string, string[]>? Errors = null,
    int? CurrentRevisionVersion = null);

public sealed record ArticlePageResult(
    ArticleResultStatus Status,
    ArticlePage? Page = null,
    IReadOnlyDictionary<string, string[]>? Errors = null);

public sealed record ArticleRevisionPageResult(
    ArticleResultStatus Status,
    ArticleRevisionPage? Page = null,
    IReadOnlyDictionary<string, string[]>? Errors = null);
