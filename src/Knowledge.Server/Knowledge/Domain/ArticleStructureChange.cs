namespace Knowledge.Server.Knowledge.Domain;

public sealed class ArticleStructureChange
{
    private ArticleStructureChange()
    {
    }

    private ArticleStructureChange(
        Guid workspaceId,
        Guid nodeId,
        int previousVersion,
        string operation,
        Guid actorId,
        DateTimeOffset occurredAt)
    {
        WorkspaceId = workspaceId;
        NodeId = nodeId;
        PreviousVersion = previousVersion;
        Version = checked(previousVersion + 1);
        Operation = operation;
        ActorId = actorId;
        OccurredAt = occurredAt;
    }

    internal static ArticleStructureChange RecordMove(
        Guid workspaceId,
        Guid nodeId,
        int previousVersion,
        Guid? previousParentId,
        Guid? parentId,
        Guid actorId,
        DateTimeOffset occurredAt) =>
        new(workspaceId, nodeId, previousVersion, "move", actorId, occurredAt)
        {
            PreviousParentId = previousParentId,
            ParentId = parentId,
        };

    internal static ArticleStructureChange RecordStatus(
        Guid workspaceId,
        Guid nodeId,
        int previousVersion,
        KnowledgeNodeStatus previousStatus,
        KnowledgeNodeStatus status,
        Guid actorId,
        DateTimeOffset occurredAt) =>
        new(workspaceId, nodeId, previousVersion, status == KnowledgeNodeStatus.Archived ? "archive" : "restore",
            actorId, occurredAt)
        {
            PreviousStatus = previousStatus,
            Status = status,
        };

    public Guid WorkspaceId { get; private set; }

    public Guid NodeId { get; private set; }

    public int PreviousVersion { get; private set; }

    public int Version { get; private set; }

    public string Operation { get; private set; } = null!;

    public Guid? PreviousParentId { get; private set; }

    public Guid? ParentId { get; private set; }

    public KnowledgeNodeStatus? PreviousStatus { get; private set; }

    public KnowledgeNodeStatus? Status { get; private set; }

    public Guid ActorId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }
}
