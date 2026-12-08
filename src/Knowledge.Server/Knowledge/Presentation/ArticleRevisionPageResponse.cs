using Knowledge.Server.Knowledge.Features;

namespace Knowledge.Server.Knowledge.Presentation;

internal sealed record ArticleRevisionPageResponse(IReadOnlyList<ArticleRevisionResponse> Items, string? NextCursor)
{
    public static ArticleRevisionPageResponse From(ArticleRevisionPage page) =>
        new(page.Items.Select(ArticleRevisionResponse.From).ToArray(), page.NextCursor);
}
