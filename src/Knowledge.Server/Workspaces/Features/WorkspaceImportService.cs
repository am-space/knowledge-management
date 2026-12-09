using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Domain;
using Microsoft.EntityFrameworkCore;

namespace Knowledge.Server.Workspaces.Features;

internal sealed class WorkspaceImportService(
    KnowledgeDbContext db,
    WorkspaceService workspaces,
    ITrustedActorContext actor,
    TimeProvider clock)
{
    public async Task<AuthorizedWorkspaceContext?> AuthorizeAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        var workspace = await workspaces.AuthorizeSelectionAsync(workspaceId, cancellationToken);
        if (workspace is not null && !actor.SupportsLocalWorkspaceImport)
        {
            throw new WorkspaceAccessDeniedException();
        }

        return workspace;
    }

    public async Task<WorkspaceImportResult> ImportAsync(
        AuthorizedWorkspaceContext workspace,
        WorkspaceExportDocument document,
        CancellationToken cancellationToken)
    {
        var validation = WorkspaceImportValidation.Validate(document, db.Database.IsNpgsql());
        if (validation is not null)
        {
            return new(WorkspaceImportStatus.Invalid, Error: validation);
        }

        await using var transaction = await WorkspaceWriteTransaction.BeginAsync(db, workspace.WorkspaceId, cancellationToken);
        if (await AuthorizeAsync(workspace.WorkspaceId, cancellationToken) is not { } destination ||
            destination.ActorId != workspace.ActorId)
        {
            return new(WorkspaceImportStatus.NotFound);
        }

        if (await db.KnowledgeNodes.AnyAsync(node =>
                node.WorkspaceId == destination.WorkspaceId && node.Type == KnowledgeNodeType.Article, cancellationToken))
        {
            return new(WorkspaceImportStatus.DestinationNotEmpty);
        }

        var summary = await WorkspaceImportWriter.SaveAsync(db, destination.WorkspaceId, document,
            clock.GetUtcNow(), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(WorkspaceImportStatus.Imported, summary);
    }
}

internal enum WorkspaceImportStatus { Imported, Invalid, NotFound, DestinationNotEmpty }

internal sealed record WorkspaceImportResult(
    WorkspaceImportStatus Status,
    WorkspaceImportSummary? Summary = null,
    WorkspaceImportError? Error = null);

internal sealed record WorkspaceImportError(string Field, string Message);

public sealed record WorkspaceImportSummary(
    Guid WorkspaceId,
    int ArticleCount,
    int RevisionCount,
    int StructureChangeCount,
    int RelationCount,
    int RemappedArticleCount,
    int RemappedRevisionCount,
    int RemappedRelationCount);
