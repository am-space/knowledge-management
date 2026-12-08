using System.Data.Common;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Knowledge.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Knowledge.Server.IntegrationTests;

public sealed partial class ArticleServiceTests
{
    [Fact]
    public async Task Relations_SqlitePageSeeksEachAncestorByIdBeforeAnalyze()
    {
        await using var database = await TestDatabase.CreateAsync(PersistenceProvider.Sqlite);
        var db = database.Context;
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(db);
        var workspace = await AuthorizeHierarchyAsync(db, ownerId, workspaceId);
        var articles = new ArticleService(db, workspace, TimeProvider.System);
        var root = (await articles.CreateAsync("Root", "")).Article!;
        var source = (await articles.CreateAsync(workspace, "Source", "", root.Id)).Article!;
        var target = (await articles.CreateAsync(workspace, "Target", "", root.Id)).Article!;
        var relation = await new ArticleRelationService(db, TimeProvider.System)
            .CreateAsync(workspace, source.Id, target.Id, "relates_to", default);
        Assert.Equal(ArticleRelationResultStatus.Success, relation.Status);

        var capture = new ExplainRelationPage();
        await using var reader = database.CreateContext(capture);
        var page = await new ArticleRelationService(reader, TimeProvider.System)
            .ListAsync(workspace, source.Id, 50, null, default);
        Assert.Equal(relation.Relation!.Id, Assert.Single(page.Page!.Items).Id);

        var ancestorSteps = capture.Details.Where(detail =>
            detail.StartsWith("SEARCH parent ", StringComparison.Ordinal) ||
            detail.StartsWith("SCAN parent", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(ancestorSteps);
        Assert.All(ancestorSteps, step =>
            Assert.True(step.StartsWith("SEARCH parent ", StringComparison.Ordinal) &&
                step.Contains("(WorkspaceId=? AND Id=?)", StringComparison.Ordinal),
                $"Expected a parent lookup by workspace and ID. SQLite used {step}"));
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task Relations_CheckFullTypedGraphAndKeepProvenanceAcrossArchiveAndRemoval(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(db);
        var workspace = await AuthorizeHierarchyAsync(db, ownerId, workspaceId);
        var articles = new ArticleService(db, workspace, TimeProvider.System);
        var parent = (await articles.CreateAsync(workspace, "Parent", "", null)).Article!;
        var a = (await articles.CreateAsync("A", "")).Article!;
        var b = (await articles.CreateAsync(workspace, "B", "", parent.Id)).Article!;
        var c = (await articles.CreateAsync("C", "")).Article!;
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero));
        var service = new ArticleRelationService(db, clock);
        var structure = new ArticleHierarchyService(db, clock);
        var ab = await CreateAsync(a.Id, b.Id, "depends_on");
        var bc = await CreateAsync(b.Id, c.Id, "depends_on");
        var ca = await CreateAsync(c.Id, a.Id, "supersedes"); // A mixed-type cycle is valid.
        await CreateAsync(a.Id, b.Id, "supersedes");
        Assert.Equal(ArticleRelationResultStatus.Cycle,
            (await service.CreateAsync(workspace, b.Id, c.Id, "supersedes", default)).Status);
        var symmetric = new[]
        {
            await CreateAsync(a.Id, b.Id, "relates_to"),
            await CreateAsync(b.Id, c.Id, "relates_to"),
            await CreateAsync(c.Id, a.Id, "relates_to"),
        };
        Assert.Equal(7, await db.KnowledgeRelations.CountAsync());

        Assert.Equal(ArticleStructureResultStatus.Success, (await structure.SetStatusAsync(
            workspace, parent.Id, KnowledgeNodeStatus.Archived, 1, default)).Status);
        Assert.Equal(ArticleRelationResultStatus.ArticleNotFound,
            (await service.ListAsync(workspace, b.Id, 1, null, default)).Status);
        var page = (await service.ListAsync(workspace, a.Id, 1, null, default)).Page!;
        var next = (await service.ListAsync(workspace, a.Id, 1, page.NextCursor, default)).Page!;
        Assert.NotNull(page.NextCursor);
        Assert.Null(next.NextCursor);
        var visible = new[] { Assert.Single(page.Items).Id, Assert.Single(next.Items).Id };
        Assert.Equal(new[] { ca.Id, symmetric[2].Id }.OrderBy(id => id), visible);
        Assert.Equal(ArticleRelationResultStatus.Cycle,
            (await service.CreateAsync(workspace, c.Id, a.Id, "depends_on", default)).Status);
        Assert.Equal(ArticleRelationResultStatus.Archived,
            (await service.CreateAsync(workspace, b.Id, c.Id, "supersedes", default)).Status);
        Assert.Equal(ArticleRelationResultStatus.Archived, await service.RemoveAsync(workspace, ab.Id, default));
        Assert.Null((await ReadRowAsync(ab.Id)).RemovedAt);

        Assert.Equal(ArticleStructureResultStatus.Success, (await structure.SetStatusAsync(
            workspace, parent.Id, KnowledgeNodeStatus.Active, 2, default)).Status);
        var restoredLinks = (await service.ListAsync(workspace, b.Id, 100, null, default)).Page!.Items;
        Assert.Contains(restoredLinks, link => link.Id == ab.Id && link.Direction == "incoming");
        Assert.Contains(restoredLinks, link => link.Id == bc.Id && link.Direction == "outgoing");

        clock.Advance(TimeSpan.FromMinutes(1));
        var removedAt = clock.GetUtcNow();
        Assert.Equal(ArticleRelationResultStatus.Success, await service.RemoveAsync(workspace, ab.Id, default));
        // A removed edge no longer participates in cycle checks.
        var reverse = await CreateAsync(c.Id, a.Id, "depends_on");
        Assert.Equal(ArticleRelationResultStatus.Success, await service.RemoveAsync(workspace, reverse.Id, default));
        var recreated = await CreateAsync(a.Id, b.Id, "depends_on");
        Assert.NotEqual(ab.Id, recreated.Id);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(ArticleStructureResultStatus.Success, (await structure.SetStatusAsync(
            workspace, parent.Id, KnowledgeNodeStatus.Archived, 3, default)).Status);
        Assert.Equal(ArticleRelationResultStatus.Success, await service.RemoveAsync(workspace, ab.Id, default));
        var removed = await ReadRowAsync(ab.Id);
        Assert.Equal(ab.CreatedAt, removed.CreatedAt);
        Assert.Equal(ownerId, removed.CreatedBy);
        Assert.Equal(removedAt, removed.RemovedAt);
        Assert.Equal(ownerId, removed.RemovedBy);
        Assert.Null((await ReadRowAsync(recreated.Id)).RemovedAt);
        foreach (var article in new[] { a, b, c })
        {
            var stored = await db.KnowledgeNodes.AsNoTracking().SingleAsync(node => node.Id == article.Id);
            Assert.Equal(article.StructureVersion, stored.StructureVersion);
            Assert.Equal(article.CurrentRevision.Id, stored.CurrentRevisionId);
        }
        Assert.Equal(4, await db.KnowledgeRevisions.CountAsync());

        async Task<ArticleRelation> CreateAsync(Guid source, Guid target, string type)
        {
            var result = await service.CreateAsync(workspace, source, target, type, default);
            Assert.Equal(ArticleRelationResultStatus.Success, result.Status);
            return result.Relation!;
        }

        Task<KnowledgeRelation> ReadRowAsync(Guid id) =>
            db.KnowledgeRelations.AsNoTracking().SingleAsync(relation => relation.Id == id);
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite, true)]
    [InlineData(PersistenceProvider.Sqlite, false)]
    [InlineData(PersistenceProvider.PostgreSql, true)]
    [InlineData(PersistenceProvider.PostgreSql, false)]
    [Trait("Category", "PostgreSql")]
    public async Task Relations_CompetingCreatesCommitOneEdge(PersistenceProvider provider, bool symmetric)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(db);
        var workspace = await AuthorizeHierarchyAsync(db, ownerId, workspaceId);
        var articles = new ArticleService(db, workspace, TimeProvider.System);
        var a = (await articles.CreateAsync("A", "")).Article!;
        var b = (await articles.CreateAsync("B", "")).Article!;

        var gate = new ConcurrentConnectionGate();
        await using var first = database.CreateContext(gate);
        await using var second = database.CreateContext(gate);
        var type = symmetric ? "relates_to" : "depends_on";
        var results = await Task.WhenAll(
            new ArticleRelationService(first, TimeProvider.System).CreateAsync(workspace, a.Id, b.Id, type, default),
            new ArticleRelationService(second, TimeProvider.System).CreateAsync(workspace, b.Id, a.Id, type, default));
        var winner = Assert.Single(results, result => result.Status == ArticleRelationResultStatus.Success).Relation!;
        Assert.Single(results, result => result.Status ==
            (symmetric ? ArticleRelationResultStatus.Duplicate : ArticleRelationResultStatus.Cycle));
        var edge = Assert.Single(await db.KnowledgeRelations.AsNoTracking().ToListAsync());
        Assert.Equal(winner.Id, edge.Id);
        Assert.Equal(ownerId, edge.CreatedBy);
        Assert.Null(edge.RemovedAt);
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite, true)]
    [InlineData(PersistenceProvider.Sqlite, false)]
    [InlineData(PersistenceProvider.PostgreSql, true)]
    [InlineData(PersistenceProvider.PostgreSql, false)]
    [Trait("Category", "PostgreSql")]
    public async Task Relations_RaceWithArchiveUsesCommittedAncestry(PersistenceProvider provider, bool archiveFirst)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(db);
        var workspace = await AuthorizeHierarchyAsync(db, ownerId, workspaceId);
        var articles = new ArticleService(db, workspace, TimeProvider.System);
        var parent = (await articles.CreateAsync("Parent", "")).Article!;
        var source = (await articles.CreateAsync(workspace, "Source", "", parent.Id)).Article!;
        var target = (await articles.CreateAsync("Target", "")).Article!;

        var hold = new HoldStructureOrContentSave();
        var probe = new WriteConnectionProbe();
        await using var first = database.CreateContext(hold);
        await using var second = database.CreateContext(probe);
        var archiver = new ArticleHierarchyService(archiveFirst ? first : second, TimeProvider.System);
        var linker = new ArticleRelationService(archiveFirst ? second : first, TimeProvider.System);
        Task<ArticleStructureResult> ArchiveAsync() =>
            archiver.SetStatusAsync(workspace, parent.Id, KnowledgeNodeStatus.Archived, 1, default);
        Task<ArticleRelationResult> LinkAsync() =>
            linker.CreateAsync(workspace, source.Id, target.Id, "relates_to", default);
        var archive = archiveFirst ? ArchiveAsync() : null;
        var link = archiveFirst ? null : LinkAsync();
        try
        {
            await hold.Reached.WaitAsync(TimeSpan.FromSeconds(10));
            archive ??= Task.Run(ArchiveAsync);
            link ??= Task.Run(LinkAsync);
            await probe.Opening.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            hold.Release();
        }

        Assert.Equal(ArticleStructureResultStatus.Success, (await archive).Status);
        Assert.Equal(archiveFirst ? ArticleRelationResultStatus.Archived : ArticleRelationResultStatus.Success,
            (await link).Status);
        Assert.Equal(archiveFirst ? 0 : 1, await db.KnowledgeRelations.CountAsync());
        var list = await new ArticleRelationService(db, TimeProvider.System).ListAsync(workspace, target.Id, 50, null, default);
        Assert.Empty(list.Page!.Items);
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task Relations_RollBackStagedProvenanceAndAllowRetry(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(db);
        var workspace = await AuthorizeHierarchyAsync(db, ownerId, workspaceId);
        var articles = new ArticleService(db, workspace, TimeProvider.System);
        var a = (await articles.CreateAsync("A", "")).Article!;
        var b = (await articles.CreateAsync("B", "")).Article!;
        using var cancellation = new CancellationTokenSource();
        var interceptor = new InterruptRelationCommit(cancellation);
        await using var writer = database.CreateContext(interceptor);
        var service = new ArticleRelationService(writer, TimeProvider.System);

        interceptor.FailNextSave = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateAsync(workspace, a.Id, b.Id, "depends_on", default));
        Assert.Empty(await db.KnowledgeRelations.AsNoTracking().ToListAsync());
        var created = (await service.CreateAsync(workspace, a.Id, b.Id, "depends_on", default)).Relation!;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RemoveAsync(workspace, created.Id, cancellation.Token));
        var live = Assert.Single(await db.KnowledgeRelations.AsNoTracking().ToListAsync());
        Assert.Null(live.RemovedAt);
        Assert.Null(live.RemovedBy);
        Assert.Equal(ArticleRelationResultStatus.Success, await service.RemoveAsync(workspace, created.Id, default));
        var removed = Assert.Single(await db.KnowledgeRelations.AsNoTracking().ToListAsync());
        Assert.Equal(created.Id, removed.Id);
        Assert.NotNull(removed.RemovedAt);
        Assert.Equal(ownerId, removed.RemovedBy);
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task Relations_StorageRejectsInvalidRows(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var (ownerId, workspaceId, otherWorkspaceId) = await SeedWorkspacesAsync(db);
        var articles = new ArticleService(db, new StubWorkspaceContext(workspaceId, ownerId), TimeProvider.System);
        var foreignArticles = new ArticleService(db, new StubWorkspaceContext(otherWorkspaceId, ownerId), TimeProvider.System);
        var a = (await articles.CreateAsync("A", "")).Article!.Id;
        var b = (await articles.CreateAsync("B", "")).Article!.Id;
        var foreign = (await foreignArticles.CreateAsync("Foreign", "")).Article!.Id;
        var (low, high) = a.CompareTo(b) < 0 ? (a, b) : (b, a);
        await InsertAsync(low, high, "relates_to");
        await Assert.ThrowsAnyAsync<DbException>(() => InsertAsync(low, high, "relates_to"));
        await Assert.ThrowsAnyAsync<DbException>(() => InsertAsync(high, low, "relates_to"));
        await Assert.ThrowsAnyAsync<DbException>(() => InsertAsync(a, a, "depends_on"));
        await Assert.ThrowsAnyAsync<DbException>(() => InsertAsync(a, b, "unknown"));
        await Assert.ThrowsAnyAsync<DbException>(() => InsertAsync(a, foreign, "depends_on"));
        await Assert.ThrowsAnyAsync<DbException>(() => InsertAsync(foreign, b, "depends_on"));
        await Assert.ThrowsAnyAsync<DbException>(() => InsertAsync(a, b, "depends_on", ownerId));
        Assert.Single(await db.KnowledgeRelations.AsNoTracking().ToListAsync());

        Task<int> InsertAsync(Guid source, Guid target, string type, Guid? removedBy = null) =>
            db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "KnowledgeRelations"
                    ("Id", "WorkspaceId", "SourceNodeId", "TargetNodeId", "Type", "CreatedAt", "CreatedBy", "RemovedBy")
                VALUES ({Guid.NewGuid()}, {workspaceId}, {source}, {target}, {type}, {DateTimeOffset.UtcNow},
                        {ownerId}, {removedBy})
                """);
    }

    private sealed class ExplainRelationPage : DbCommandInterceptor
    {
        public List<string> Details { get; } = [];

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            // Explain the real service command, with the same bindings and fresh migration schema.
            await using var explain = command.Connection!.CreateCommand();
            explain.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
            foreach (DbParameter bound in command.Parameters)
            {
                var parameter = explain.CreateParameter();
                parameter.ParameterName = bound.ParameterName;
                parameter.DbType = bound.DbType;
                parameter.Value = bound.Value;
                explain.Parameters.Add(parameter);
            }

            await using var plan = await explain.ExecuteReaderAsync(cancellationToken);
            while (await plan.ReadAsync(cancellationToken))
            {
                Details.Add(plan.GetString(3));
            }

            return result;
        }
    }

    private sealed class InterruptRelationCommit(CancellationTokenSource cancellation) : SaveChangesInterceptor
    {
        public bool FailNextSave { get; set; }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (FailNextSave)
            {
                FailNextSave = false;
                throw new InvalidOperationException("Injected failure after writing the relation.");
            }

            if (cancellationToken == cancellation.Token)
            {
                cancellation.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }

            return ValueTask.FromResult(result);
        }
    }
}
