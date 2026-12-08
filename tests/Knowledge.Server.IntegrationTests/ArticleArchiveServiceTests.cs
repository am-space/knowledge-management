using System.Data.Common;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Knowledge.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Knowledge.Server.IntegrationTests;

public sealed partial class ArticleServiceTests
{
    [Theory]
    [InlineData(PersistenceProvider.Sqlite, true, true)]
    [InlineData(PersistenceProvider.Sqlite, true, false)]
    [InlineData(PersistenceProvider.Sqlite, false, true)]
    [InlineData(PersistenceProvider.Sqlite, false, false)]
    [InlineData(PersistenceProvider.PostgreSql, true, true)]
    [InlineData(PersistenceProvider.PostgreSql, true, false)]
    [InlineData(PersistenceProvider.PostgreSql, false, true)]
    [InlineData(PersistenceProvider.PostgreSql, false, false)]
    [Trait("Category", "PostgreSql")]
    public async Task Archive_RacingContentWriteUsesTheCommittedAncestorStatus(
        PersistenceProvider provider, bool archiveFirst, bool createChild)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(db);
        var workspace = await AuthorizeHierarchyAsync(db, ownerId, workspaceId);
        var seed = new ArticleService(db, workspace, TimeProvider.System);
        var parent = (await seed.CreateAsync(workspace, "Parent", "", null)).Article!;
        var child = (await seed.CreateAsync(workspace, "Child", "Original", parent.Id)).Article!;

        var pendingSave = new HoldStructureOrContentSave();
        var connectionProbe = new WriteConnectionProbe();
        await using var firstDb = database.CreateContext(pendingSave);
        await using var secondDb = database.CreateContext(connectionProbe);
        var archiveService = new ArticleHierarchyService(archiveFirst ? firstDb : secondDb, TimeProvider.System);
        var writer = new ArticleService(archiveFirst ? secondDb : firstDb, workspace, TimeProvider.System);
        Task<ArticleStructureResult> ArchiveAsync() =>
            archiveService.SetStatusAsync(workspace, parent.Id, KnowledgeNodeStatus.Archived, 1, default);
        Task<ArticleResult> WriteAsync() => createChild
            ? writer.CreateAsync(workspace, "Grandchild", "New", child.Id)
            : writer.UpdateAsync(workspace, child.Id, 1, "Edited", "New");

        Task<ArticleStructureResult>? archive = archiveFirst ? ArchiveAsync() : null;
        Task<ArticleResult>? write = archiveFirst ? null : WriteAsync();
        try
        {
            await pendingSave.Reached.WaitAsync(TimeSpan.FromSeconds(10));
            if (archiveFirst)
            {
                write = Task.Run(WriteAsync);
            }
            else
            {
                archive = Task.Run(ArchiveAsync);
            }
            await connectionProbe.Opening.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            pendingSave.Release();
        }

        await Task.WhenAll(archive!, write!);
        Assert.Equal(ArticleStructureResultStatus.Success, (await archive!).Status);
        var writeResult = await write!;
        Assert.Equal(archiveFirst
            ? ArticleResultStatus.NotFound
            : createChild ? ArticleResultStatus.Created : ArticleResultStatus.Updated, writeResult.Status);
        Assert.Equal(ArticleResultStatus.NotFound, (await seed.GetAsync(workspace, child.Id)).Status);
        Assert.Equal(!archiveFirst && createChild ? 3 : 2, await db.KnowledgeNodes.CountAsync());
        Assert.Equal(archiveFirst ? 2 : 3, await db.KnowledgeRevisions.CountAsync());
        var audit = Assert.Single(await db.ArticleStructureChanges.AsNoTracking().ToListAsync());
        Assert.Equal(parent.Id, audit.NodeId);
        Assert.Equal(KnowledgeNodeStatus.Archived, audit.Status);

        var restored = await new ArticleHierarchyService(db, TimeProvider.System)
            .SetStatusAsync(workspace, parent.Id, KnowledgeNodeStatus.Active, 2, default);
        Assert.Equal(3, restored.Article!.StructureVersion);
        var recoveredChild = (await seed.GetAsync(workspace, child.Id)).Article!;
        Assert.Equal(archiveFirst || createChild ? "Original" : "New", recoveredChild.CurrentRevision.ContentMarkdown);
        if (!archiveFirst && createChild)
        {
            var grandchild = (await seed.GetAsync(workspace, writeResult.Article!.Id)).Article!;
            Assert.Equal(child.Id, grandchild.ParentId);
        }
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task Archive_CompetesWithMoveOnTheSameStructureVersion(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(db);
        var workspace = await AuthorizeHierarchyAsync(db, ownerId, workspaceId);
        var seed = new ArticleService(db, workspace, TimeProvider.System);
        var parent = (await seed.CreateAsync(workspace, "Parent", "", null)).Article!;
        var child = (await seed.CreateAsync(workspace, "Child", "Original", null)).Article!;

        var gate = new ConcurrentConnectionGate();
        await using var mover = database.CreateContext(gate);
        await using var archiver = database.CreateContext(gate);
        var results = await Task.WhenAll(
            new ArticleHierarchyService(mover, TimeProvider.System).MoveAsync(workspace, child.Id, parent.Id, 1, default),
            new ArticleHierarchyService(archiver, TimeProvider.System).SetStatusAsync(
                workspace, child.Id, KnowledgeNodeStatus.Archived, 1, default));
        Assert.Single(results, item => item.Status == ArticleStructureResultStatus.Success);
        var stale = Assert.Single(results, item => item.Status == ArticleStructureResultStatus.StructureConflict);
        Assert.Equal(2, stale.CurrentStructureVersion);
        var row = Assert.Single(await db.ArticleStructureChanges.AsNoTracking().ToListAsync());
        var stored = await db.KnowledgeNodes.AsNoTracking().SingleAsync(node => node.Id == child.Id);
        Assert.Equal(child.CurrentRevision.Id, stored.CurrentRevisionId);
        Assert.Equal(2, row.Version);
        Assert.Equal(2, stored.StructureVersion);
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task Archive_CancellationRollsBackStatusAndAllowsRetry(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(db);
        var workspace = await AuthorizeHierarchyAsync(db, ownerId, workspaceId);
        var seed = new ArticleService(db, workspace, TimeProvider.System);
        var root = (await seed.CreateAsync(workspace, "Root", "", null)).Article!;
        using var cancellation = new CancellationTokenSource();
        await using var writer = database.CreateContext(new CancelStructureAudit(cancellation));
        var service = new ArticleHierarchyService(writer, TimeProvider.System);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SetStatusAsync(
            workspace, root.Id, KnowledgeNodeStatus.Archived, 1, cancellation.Token));
        Assert.Equal(root, (await seed.GetAsync(workspace, root.Id)).Article);
        Assert.Empty(await db.ArticleStructureChanges.AsNoTracking().ToListAsync());

        var result = await service.SetStatusAsync(workspace, root.Id, KnowledgeNodeStatus.Archived, 1, default);
        Assert.Equal(ArticleStructureResultStatus.Success, result.Status);
        Assert.Equal(2, result.Article!.StructureVersion);
        Assert.Single(await db.ArticleStructureChanges.AsNoTracking().ToListAsync());
    }

    private sealed class HoldStructureOrContentSave : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reached => _reached.Task;

        public void Release() => _release.TrySetResult();

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            _reached.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            return result;
        }
    }

    private sealed class WriteConnectionProbe : DbConnectionInterceptor
    {
        private readonly TaskCompletionSource _opening = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Opening => _opening.Task;

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            _opening.TrySetResult();
            return ValueTask.FromResult(result);
        }
    }
}
