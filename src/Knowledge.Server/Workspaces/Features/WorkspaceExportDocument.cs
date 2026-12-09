namespace Knowledge.Server.Workspaces.Features;

internal sealed record WorkspaceExportResult(
    WorkspaceExportDocument? Document = null,
    WorkspaceExportFailure? Failure = null);

internal sealed record WorkspaceExportFailure(Guid ArticleId, WorkspaceExportFailureReason Reason);

internal enum WorkspaceExportFailureReason { MissingCurrentRevision, InvalidRevisionSequence, MissingHierarchyReference }

public sealed record WorkspaceExportDocument(
    int FormatVersion,
    WorkspaceExportMetadata Workspace,
    IReadOnlyList<WorkspaceExportArticle> Articles,
    IReadOnlyList<WorkspaceExportRevision> Revisions,
    IReadOnlyList<WorkspaceExportStructureChange> StructureChanges,
    IReadOnlyList<WorkspaceExportRelation> Relations)
{
    internal const int CurrentFormatVersion = 1;

    internal Guid? FindArticleWithInvalidRevisionSequence()
    {
        // The snapshot orders both lists by Article ID and each revision history by version.
        var revisionIndex = 0;
        foreach (var article in Articles)
        {
            var firstRevisionIndex = revisionIndex;
            while (revisionIndex < Revisions.Count && Revisions[revisionIndex].NodeId == article.Id)
            {
                if (Revisions[revisionIndex].Version != revisionIndex - firstRevisionIndex + 1)
                {
                    return article.Id;
                }

                revisionIndex++;
            }

            if (revisionIndex == firstRevisionIndex || Revisions[revisionIndex - 1].Id != article.CurrentRevisionId)
            {
                return article.Id;
            }
        }

        return null;
    }
}

public sealed record WorkspaceExportMetadata(Guid Id, string Name, DateTime CreatedAt, Guid CreatedBy);

public sealed record WorkspaceExportArticle(
    Guid Id,
    Guid? ParentId,
    Guid? InitialParentId,
    Guid CurrentRevisionId,
    string Status,
    int StructureVersion,
    DateTime CreatedAt,
    Guid CreatedBy);

public sealed record WorkspaceExportRevision(
    Guid Id,
    Guid NodeId,
    int Version,
    string Title,
    string ContentMarkdown,
    DateTime CreatedAt,
    Guid CreatedBy);

public sealed record WorkspaceExportStructureChange(
    Guid NodeId,
    int PreviousVersion,
    int Version,
    string Operation,
    Guid? PreviousParentId,
    Guid? ParentId,
    string? PreviousStatus,
    string? Status,
    DateTime OccurredAt,
    Guid ActorId);

public sealed record WorkspaceExportRelation(
    Guid Id,
    Guid SourceId,
    Guid TargetId,
    string Type,
    DateTime CreatedAt,
    Guid CreatedBy,
    DateTime? RemovedAt,
    Guid? RemovedBy);
