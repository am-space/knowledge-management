namespace Knowledge.Server.Knowledge.Domain;

public sealed class ArticleStructureChange
{
    private ArticleStructureChange()
    {
    }

    internal static ArticleStructureChange RecordMove(
        Guid workspaceId,
        Guid nodeId,
        int previousVersion,
        Guid? previousParentId,
        Guid? parentId,
        Guid actorId,
        DateTimeOffset occurredAt) =>
        new()
        {
            WorkspaceId = workspaceId,
            NodeId = nodeId,
            PreviousVersion = previousVersion,
            Version = checked(previousVersion + 1),
            Operation = "move",
            PreviousParentId = previousParentId,
            ParentId = parentId,
            ActorId = actorId,
            OccurredAt = occurredAt,
        };

    public Guid WorkspaceId { get; private set; }

    public Guid NodeId { get; private set; }

    public int PreviousVersion { get; private set; }

    public int Version { get; private set; }

    public string Operation { get; private set; } = null!;

    public Guid? PreviousParentId { get; private set; }

    public Guid? ParentId { get; private set; }

    public Guid ActorId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }
}
