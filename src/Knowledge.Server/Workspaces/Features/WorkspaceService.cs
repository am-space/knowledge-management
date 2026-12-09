using Knowledge.Server.Common;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Workspaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace Knowledge.Server.Workspaces.Features;

public sealed class WorkspaceService(
    KnowledgeDbContext dbContext,
    ITrustedActorContext actorContext,
    TimeProvider timeProvider)
{
    public const int DefaultPageSize = KeysetPagination.DefaultPageSize;
    public const int MaximumPageSize = KeysetPagination.MaximumPageSize;
    public const int MaximumCursorLength = KeysetPagination.MaximumCursorLength;

    public async Task<WorkspaceResult> CreateAsync(
        string? name,
        CancellationToken cancellationToken = default)
    {
        var actorId = GetActorId();
        var errors = ValidateName(name);
        if (errors is not null)
        {
            return new WorkspaceResult(WorkspaceResultStatus.ValidationFailed, Errors: errors);
        }

        var now = timeProvider.GetUtcNow();
        var createdAt = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        var workspace = new Workspace(Guid.NewGuid(), name!, actorId, createdAt);
        var membership = new Membership(workspace.Id, actorId, MembershipRole.Owner, createdAt);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        dbContext.Workspaces.Add(workspace);
        dbContext.Memberships.Add(membership);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            finally
            {
                dbContext.Entry(membership).State = EntityState.Detached;
                dbContext.Entry(workspace).State = EntityState.Detached;
            }

            throw;
        }

        return new WorkspaceResult(WorkspaceResultStatus.Created, ToInfo(workspace));
    }

    public async Task<WorkspacePageResult> ListAsync(
        int pageSize = DefaultPageSize,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        var (actorId, defaultWorkspaceId) = await AuthorizeListAsync(cancellationToken);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (pageSize is < 1 or > MaximumPageSize)
        {
            errors["pageSize"] = ["Page size must be between 1 and 100."];
        }

        var continuation = cursor is null ? null : KeysetPagination.Decode<CursorState>(cursor);
        if (cursor is not null &&
            (continuation is not { Version: 1, Operation: "workspaces" } ||
             continuation.ActorId != actorId || continuation.PageSize != pageSize ||
             continuation.Id == Guid.Empty || continuation.CreatedAt.Offset != TimeSpan.Zero))
        {
            errors["cursor"] = ["Cursor is invalid for this workspace list."];
        }

        if (errors.Count != 0)
        {
            return new WorkspacePageResult(Errors: errors);
        }

        var workspaces = (await WorkspaceListing.ListOwnedAsync(
                dbContext,
                actorId,
                pageSize + 1,
                continuation?.CreatedAt,
                continuation?.Id,
                cancellationToken))
            .Select(ToInfo)
            .ToList();

        var hasMore = workspaces.Count > pageSize;
        if (hasMore)
        {
            workspaces.RemoveAt(pageSize);
        }

        var last = workspaces.LastOrDefault();
        var nextCursor = hasMore && last is not null
            ? KeysetPagination.Encode(new CursorState(1, "workspaces", actorId, pageSize, last.CreatedAt, last.Id))
            : null;

        return new WorkspacePageResult(new WorkspacePage(workspaces, nextCursor, defaultWorkspaceId));
    }

    internal async Task<(Guid ActorId, Guid DefaultWorkspaceId)> AuthorizeListAsync(
        CancellationToken cancellationToken)
    {
        var actorId = GetActorId();
        var defaultWorkspaceId = actorContext.DefaultWorkspaceId;
        if (defaultWorkspaceId == Guid.Empty ||
            !await IsOwnerAsync(defaultWorkspaceId, actorId, cancellationToken))
        {
            throw new WorkspaceAccessDeniedException();
        }

        return (actorId, defaultWorkspaceId);
    }

    public async Task<WorkspaceInfo?> GetAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default) =>
        await FindOwnedWorkspaceAsync(workspaceId, GetActorId(), cancellationToken);

    internal async Task<WorkspaceExportResult> ExportAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        var actorId = GetActorId();
        var result = await WorkspaceExportReader.ReadAsync(
            dbContext, token => FindOwnedWorkspaceAsync(workspaceId, actorId, token), cancellationToken);
        if (result.Document?.FindArticleWithInvalidRevisionSequence() is Guid articleId)
        {
            return new(Failure: new(articleId, WorkspaceExportFailureReason.InvalidRevisionSequence));
        }

        return result;
    }

    public async Task<AuthorizedWorkspaceContext?> AuthorizeSelectionAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        var actorId = GetActorId();
        return await IsOwnerAsync(workspaceId, actorId, cancellationToken)
            ? new AuthorizedWorkspaceContext(workspaceId, actorId)
            : null;
    }

    public async Task<WorkspaceResult> RenameAsync(
        Guid workspaceId,
        string? name,
        CancellationToken cancellationToken = default)
    {
        var actorId = GetActorId();
        var current = await OwnedWorkspaces(actorId)
            .Where(workspace => workspace.Id == workspaceId)
            .Select(workspace => new WorkspaceInfo(
                workspace.Id,
                workspace.Name,
                workspace.CreatedAt,
                workspace.CreatedBy))
            .SingleOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return new WorkspaceResult(WorkspaceResultStatus.NotFound);
        }

        var errors = ValidateName(name);
        if (errors is not null)
        {
            return new WorkspaceResult(WorkspaceResultStatus.ValidationFailed, Errors: errors);
        }

        var normalizedName = name!.Trim();
        if (current.Name == normalizedName)
        {
            return new WorkspaceResult(WorkspaceResultStatus.Updated, current);
        }

        // The predicate retains tenant scope even if an owner membership changes between reads.
        var updated = await OwnedWorkspaces(actorId)
            .Where(workspace => workspace.Id == workspaceId)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(workspace => workspace.Name, normalizedName),
                cancellationToken);
        if (updated == 0)
        {
            return new WorkspaceResult(WorkspaceResultStatus.NotFound);
        }

        return new WorkspaceResult(
            WorkspaceResultStatus.Updated,
            current with { Name = normalizedName });
    }

    private Task<WorkspaceInfo?> FindOwnedWorkspaceAsync(
        Guid workspaceId,
        Guid actorId,
        CancellationToken cancellationToken) =>
        OwnedWorkspaces(actorId)
            .Where(workspace => workspace.Id == workspaceId)
            .Select(workspace => new WorkspaceInfo(
                workspace.Id,
                workspace.Name,
                workspace.CreatedAt,
                workspace.CreatedBy))
            .SingleOrDefaultAsync(cancellationToken);

    private IQueryable<Workspace> OwnedWorkspaces(Guid actorId) =>
        dbContext.Workspaces.AsNoTracking()
            .Where(workspace => dbContext.Memberships.Any(membership =>
                membership.WorkspaceId == workspace.Id &&
                membership.UserId == actorId &&
                membership.Role == MembershipRole.Owner));

    private Task<bool> IsOwnerAsync(Guid workspaceId, Guid actorId, CancellationToken cancellationToken) =>
        dbContext.Memberships.AsNoTracking().AnyAsync(membership =>
            membership.WorkspaceId == workspaceId &&
            membership.UserId == actorId &&
            membership.Role == MembershipRole.Owner,
            cancellationToken);

    private Guid GetActorId()
    {
        var actorId = actorContext.ActorId;
        return actorId != Guid.Empty
            ? actorId
            : throw new WorkspaceAccessDeniedException { MissingTrustedActor = true };
    }

    private static Dictionary<string, string[]>? ValidateName(string? name)
    {
        var normalized = name?.Trim();
        if (string.IsNullOrEmpty(normalized))
        {
            return new(StringComparer.Ordinal) { ["name"] = ["Workspace name is required."] };
        }

        return normalized.Length > Workspace.MaxNameLength
            ? new(StringComparer.Ordinal)
            {
                ["name"] = [$"Workspace name cannot exceed {Workspace.MaxNameLength} characters."],
            }
            : null;
    }

    private static WorkspaceInfo ToInfo(Workspace workspace) =>
        new(workspace.Id, workspace.Name, workspace.CreatedAt, workspace.CreatedBy);

    private sealed record CursorState(
        int Version,
        string Operation,
        Guid ActorId,
        int PageSize,
        DateTimeOffset CreatedAt,
        Guid Id);
}

public sealed record WorkspaceInfo(Guid Id, string Name, DateTimeOffset CreatedAt, Guid CreatedBy);

public sealed record WorkspacePage(
    IReadOnlyList<WorkspaceInfo> Items,
    string? NextCursor,
    Guid DefaultWorkspaceId);

public sealed record WorkspacePageResult(
    WorkspacePage? Page = null,
    IReadOnlyDictionary<string, string[]>? Errors = null);

public enum WorkspaceResultStatus { Created, Updated, NotFound, ValidationFailed }

public sealed record WorkspaceResult(
    WorkspaceResultStatus Status,
    WorkspaceInfo? Workspace = null,
    IReadOnlyDictionary<string, string[]>? Errors = null);
