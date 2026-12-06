using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Knowledge.Server.Common;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Workspaces.Features;

namespace Knowledge.Server.Search.Features;

public sealed class ArticleSearchService(KnowledgeDbContext dbContext)
{
    private const int MaximumQueryLength = 200;

    public async Task<ArticleSearchResult> SearchAsync(
        AuthorizedWorkspaceContext workspace,
        string? query,
        int pageSize = KeysetPagination.DefaultPageSize,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var terms = query is { Length: > 0 and <= MaximumQueryLength } ? GetTerms(query) : [];
        if (terms.Length == 0)
        {
            errors["q"] = [$"Search requires at least one word or number in at most {MaximumQueryLength} characters."];
        }

        if (pageSize is < 1 or > KeysetPagination.MaximumPageSize)
        {
            errors["pageSize"] = ["Page size must be between 1 and 100."];
        }

        var queryHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(' ', terms))));
        var continuation = cursor is null ? null : KeysetPagination.Decode<CursorState>(cursor);
        if (cursor is not null &&
            (continuation is not { Version: 1, Operation: "article-search", Rank: 0 or 1 } ||
             continuation.ActorId != workspace.ActorId || continuation.WorkspaceId != workspace.WorkspaceId ||
             continuation.QueryHash != queryHash || continuation.PageSize != pageSize || continuation.Id == Guid.Empty))
        {
            errors["cursor"] = ["Cursor is invalid for this Article search."];
        }

        if (errors.Count != 0)
        {
            return new ArticleSearchResult(null, errors);
        }

        var matches = await ArticleSearchIndex.ReadAsync(
            dbContext, workspace.WorkspaceId, terms, pageSize + 1,
            continuation?.Rank ?? -1, continuation?.Id ?? Guid.Empty, cancellationToken);
        string? nextCursor = null;
        if (matches.Count > pageSize)
        {
            matches.RemoveAt(pageSize);
            var last = matches[^1];
            nextCursor = KeysetPagination.Encode(new CursorState(
                1, "article-search", workspace.ActorId, workspace.WorkspaceId, queryHash, pageSize, last.Rank, last.Id));
        }

        return new ArticleSearchResult(new ArticleSearchPage(
            matches.Select(match => new ArticleSearchHit(
                match.Id, match.WorkspaceId, match.Title, match.RevisionId, match.RevisionVersion, match.Excerpt))
                .ToList(),
            nextCursor));
    }

    private static string[] GetTerms(string query)
    {
        // Keep combining marks with their word and treat other punctuation as separators.
        var words = new StringBuilder(query.Length);
        foreach (var rune in query.EnumerateRunes())
        {
            var combiningMark = Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
            var continuesWord = combiningMark && words.Length > 0 && words[^1] != ' ';
            words.Append(Rune.IsLetterOrDigit(rune) || continuesWord ? rune.ToString() : " ");
        }

        return words.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    private sealed record CursorState(
        int Version,
        string Operation,
        Guid ActorId,
        Guid WorkspaceId,
        string QueryHash,
        int PageSize,
        int Rank,
        Guid Id);
}

public sealed record ArticleSearchHit(
    Guid Id, Guid WorkspaceId, string Title, Guid RevisionId, int RevisionVersion, string Excerpt);

public sealed record ArticleSearchPage(IReadOnlyList<ArticleSearchHit> Items, string? NextCursor);

public sealed record ArticleSearchResult(
    ArticleSearchPage? Page, IReadOnlyDictionary<string, string[]>? Errors = null);
