namespace Knowledge.Server.Knowledge.Domain;

public sealed class KnowledgeRelation
{
    internal const string RelatesTo = "relates_to";
    internal const string DependsOn = "depends_on";
    internal const string Supersedes = "supersedes";

    private KnowledgeRelation()
    {
    }

    public Guid Id { get; private set; }
    public Guid WorkspaceId { get; private set; }
    public Guid SourceNodeId { get; private set; }
    public Guid TargetNodeId { get; private set; }
    public string Type { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset? RemovedAt { get; private set; }
    public Guid? RemovedBy { get; private set; }

    internal static bool IsSupported(string? type) => type is RelatesTo or DependsOn or Supersedes;

    internal static (Guid Source, Guid Target) OrderEndpoints(string type, Guid sourceId, Guid targetId) =>
        type == RelatesTo && sourceId.CompareTo(targetId) > 0 ? (targetId, sourceId) : (sourceId, targetId);

    internal static KnowledgeRelation Create(
        Guid workspaceId, Guid sourceId, Guid targetId, string type, Guid actorId, DateTimeOffset createdAt,
        Guid? id = null)
    {
        if (!IsSupported(type) || sourceId == targetId)
        {
            throw new ArgumentException("A relation requires a supported type and distinct endpoints.");
        }

        var (source, target) = OrderEndpoints(type, sourceId, targetId);
        return new KnowledgeRelation
        {
            Id = id ?? Guid.NewGuid(),
            WorkspaceId = workspaceId,
            SourceNodeId = source,
            TargetNodeId = target,
            Type = type,
            CreatedBy = actorId,
            CreatedAt = createdAt,
        };
    }

    internal void RecordRemoval(Guid actorId, DateTimeOffset removedAt)
    {
        if (RemovedAt is not null)
        {
            return;
        }

        RemovedAt = removedAt;
        RemovedBy = actorId;
    }
}
