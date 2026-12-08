using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Knowledge.Features;
using Knowledge.Server.Workspaces.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Knowledge.Server.IntegrationTests;

public sealed partial class ArticleServiceTests
{
    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task Hierarchy_ContextBoundsThePathWithoutBoundingCycleChecks(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(db);
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var workspace = await AuthorizeHierarchyAsync(db, ownerId, workspaceId);
        var service = new ArticleHierarchyService(db, new FixedTimeProvider(now));
        var chain = new List<KnowledgeNode>();
        for (var depth = 0; depth <= ArticleHierarchyService.AncestorLimit + 1; depth++)
        {
            chain.Add(KnowledgeNode.CreateArticle(
                Guid.NewGuid(), workspaceId, Guid.NewGuid(), $"Level {depth}", "", ownerId, now,
                chain.LastOrDefault()?.Id));
        }

        db.KnowledgeNodes.AddRange(chain);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var context = Assert.IsType<ArticleContext>(await service.GetContextAsync(workspace, chain[^1].Id, default));
        Assert.True(context.HasMoreAncestors);
        Assert.Equal(chain.Skip(1).SkipLast(1).Select(node => node.Id), context.Ancestors.Select(node => node.Id));
        Assert.Equal("Level 1", context.Ancestors[0].Title);
        Assert.Equal(chain[0].Id, context.Ancestors[0].ParentId);
        Assert.Equal(chain[^2].Id, context.Article.ParentId);
        var complete = Assert.IsType<ArticleContext>(await service.GetContextAsync(workspace, chain[^2].Id, default));
        Assert.False(complete.HasMoreAncestors);
        Assert.Equal(ArticleHierarchyService.AncestorLimit, complete.Ancestors.Count);
        Assert.Equal(chain[0].Id, complete.Ancestors[0].Id);

        var cycle = await service.MoveAsync(workspace, chain[0].Id, chain[^1].Id, 1, default);
        Assert.Equal(ArticleStructureResultStatus.HierarchyConflict, cycle.Status);
        Assert.Empty(await db.ArticleStructureChanges.AsNoTracking().ToListAsync());
        var root = Assert.IsType<ArticleContext>(await service.GetContextAsync(workspace, chain[0].Id, default));
        Assert.Null(root.Article.ParentId);

        var archiveRoot = chain[0].Id;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "KnowledgeNodes" SET "Status" = 'Archived'
            WHERE "WorkspaceId" = {workspaceId} AND "Id" = {archiveRoot}
            """);
        Assert.Null(await service.GetContextAsync(workspace, chain[^1].Id, default));
        var blocked = await service.MoveAsync(workspace, chain[^1].Id, null, 1, default);
        Assert.Equal(ArticleStructureResultStatus.Archived, blocked.Status);
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task Hierarchy_OppositeMovesCommitOnlyOneAcyclicChange(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(db);
        var workspace = await AuthorizeHierarchyAsync(db, ownerId, workspaceId);
        var articles = new ArticleService(db, workspace, TimeProvider.System);
        var a = (await articles.CreateAsync(workspace, "A", "", null)).Article!;
        var b = (await articles.CreateAsync(workspace, "B", "", null)).Article!;

        var gate = new ConcurrentConnectionGate();
        await using var firstDb = database.CreateContext(gate);
        await using var secondDb = database.CreateContext(gate);
        var first = new ArticleHierarchyService(firstDb, TimeProvider.System);
        var second = new ArticleHierarchyService(secondDb, TimeProvider.System);
        var results = await Task.WhenAll(
            first.MoveAsync(workspace, a.Id, b.Id, 1, default),
            second.MoveAsync(workspace, b.Id, a.Id, 1, default));
        var winner = Assert.Single(results, result => result.Status == ArticleStructureResultStatus.Success).Article!;
        Assert.Single(results, result => result.Status == ArticleStructureResultStatus.HierarchyConflict);

        var audit = Assert.Single(await db.ArticleStructureChanges.AsNoTracking().ToListAsync());
        Assert.Equal(winner.Id, audit.NodeId);
        Assert.Equal(winner.ParentId, audit.ParentId);
        Assert.Equal(2, audit.Version);
        var loser = await db.KnowledgeNodes.AsNoTracking().SingleAsync(node => node.Id == winner.ParentId);
        Assert.Null(loser.ParentId);
        Assert.Equal(1, loser.StructureVersion);
        Assert.Equal(2, await db.KnowledgeRevisions.CountAsync());
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task Hierarchy_MoveAndContentEditPreserveBothVersions(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(db);
        var workspace = await AuthorizeHierarchyAsync(db, ownerId, workspaceId);
        var seed = new ArticleService(db, workspace, TimeProvider.System);
        var parent = (await seed.CreateAsync(workspace, "Parent", "", null)).Article!;
        var node = (await seed.CreateAsync(workspace, "Initial", "Stored", null)).Article!;

        var gate = new ConcurrentConnectionGate();
        await using var moverDb = database.CreateContext(gate);
        await using var editorDb = database.CreateContext(gate);
        var moves = new ArticleHierarchyService(moverDb, TimeProvider.System);
        var editor = new ArticleService(editorDb, workspace, TimeProvider.System);
        var move = moves.MoveAsync(workspace, node.Id, parent.Id, 1, default);
        var edit = editor.UpdateAsync(workspace, node.Id, 1, "Edited", "New");
        await Task.WhenAll(move, edit);
        Assert.Equal(ArticleStructureResultStatus.Success, (await move).Status);
        Assert.Equal(ArticleResultStatus.Updated, (await edit).Status);
        var combined = (await seed.GetAsync(workspace, node.Id)).Article!;
        Assert.Equal(parent.Id, combined.ParentId);
        Assert.Equal(2, combined.StructureVersion);
        Assert.Equal(2, combined.CurrentRevision.Version);
        Assert.Equal("New", combined.CurrentRevision.ContentMarkdown);
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task Hierarchy_CancelingAuditRollsBackTheParentChange(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(db);
        var workspace = await AuthorizeHierarchyAsync(db, ownerId, workspaceId);
        var articles = new ArticleService(db, workspace, TimeProvider.System);
        var parent = (await articles.CreateAsync(workspace, "Parent", "", null)).Article!;
        var child = (await articles.CreateAsync(workspace, "Child", "Original", parent.Id)).Article!;

        using var cancellation = new CancellationTokenSource();
        await using var writer = database.CreateContext(new CancelStructureAudit(cancellation));
        var service = new ArticleHierarchyService(writer, TimeProvider.System);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.MoveAsync(workspace, child.Id, null, 1, cancellation.Token));
        var unchanged = (await articles.GetAsync(workspace, child.Id)).Article!;
        Assert.Equal(parent.Id, unchanged.ParentId);
        Assert.Equal(1, unchanged.StructureVersion);
        Assert.Equal(child.CurrentRevision, unchanged.CurrentRevision);
        Assert.Empty(await db.ArticleStructureChanges.AsNoTracking().ToListAsync());

        var retry = await service.MoveAsync(workspace, child.Id, null, 1, default);
        Assert.Equal(ArticleStructureResultStatus.Success, retry.Status);
        Assert.Equal(2, retry.Article!.StructureVersion);
        Assert.Single(await db.ArticleStructureChanges.AsNoTracking().ToListAsync());
    }

    private static async Task<AuthorizedWorkspaceContext> AuthorizeHierarchyAsync(
        KnowledgeDbContext db, Guid ownerId, Guid workspaceId) =>
        Assert.IsType<AuthorizedWorkspaceContext>(
            await new WorkspaceService(db, new StubActorContext(ownerId, workspaceId), TimeProvider.System)
                .AuthorizeSelectionAsync(workspaceId));

    private sealed class CancelStructureAudit(CancellationTokenSource source) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (cancellationToken == source.Token)
            {
                Assert.Single(eventData.Context!.ChangeTracker.Entries<ArticleStructureChange>(),
                    entry => entry.State == EntityState.Added);
                source.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }

            return ValueTask.FromResult(result);
        }
    }
}
