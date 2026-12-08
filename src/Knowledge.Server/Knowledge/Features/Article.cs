using Knowledge.Server.Knowledge.Domain;

namespace Knowledge.Server.Knowledge.Features;

public sealed record Article(
    Guid Id,
    KnowledgeNodeType Type,
    DateTimeOffset CreatedAt,
    Guid CreatedBy,
    ArticleRevision CurrentRevision)
{
    public Guid WorkspaceId { get; init; }

    public Guid? ParentId { get; init; }

    public KnowledgeNodeStatus Status { get; init; }

    public int StructureVersion { get; init; }
}

public sealed record ArticleRevision(
    Guid Id,
    int Version,
    string Title,
    string ContentMarkdown,
    DateTimeOffset CreatedAt,
    Guid CreatedBy);

public sealed record ArticleRevisionPage(IReadOnlyList<ArticleRevision> Items, string? NextCursor);

public sealed record ArticleSummary(
    Guid Id,
    Guid WorkspaceId,
    Guid? ParentId,
    string Title,
    DateTimeOffset CreatedAt,
    Guid CurrentRevisionId,
    int CurrentRevisionVersion,
    bool HasChildren)
{
    internal string Status { get; init; } = "active";
    internal string EffectiveStatus { get; init; } = "active";
    internal int StructureVersion { get; init; }
}

public sealed record ArticlePage(IReadOnlyList<ArticleSummary> Items, string? NextCursor);
