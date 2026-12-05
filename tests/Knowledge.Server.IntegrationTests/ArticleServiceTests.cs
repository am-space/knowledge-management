using System.Data.Common;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Knowledge.Features;
using Knowledge.Server.Workspaces.Domain;
using Knowledge.Server.Workspaces.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Knowledge.Server.IntegrationTests;

public sealed class ArticleServiceTests
{
    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task ScopedNavigation_UsesStableBoundedPagesAndEligibleParents(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var (ownerId, workspaceId, otherWorkspaceId) = await SeedWorkspacesAsync(db);
        var legacy = new StubWorkspaceContext(workspaceId, ownerId);
        var actor = new StubActorContext(ownerId, workspaceId);
        var now = new DateTimeOffset(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(now.AddTicks(7));
        var service = new ArticleService(db, legacy, clock);
        var workspaces = new WorkspaceService(db, actor, clock);
        var workspace = Assert.IsType<AuthorizedWorkspaceContext>(await workspaces.AuthorizeSelectionAsync(workspaceId));
        var other = Assert.IsType<AuthorizedWorkspaceContext>(await workspaces.AuthorizeSelectionAsync(otherWorkspaceId));
        Assert.Null(await workspaces.AuthorizeSelectionAsync(Guid.NewGuid()));
        Assert.Null(await new WorkspaceService(db, new StubActorContext(Guid.NewGuid(), workspaceId), clock)
            .AuthorizeSelectionAsync(workspaceId));

        var roots = Enumerable.Range(1, 102).Reverse().Select(index => KnowledgeNode.CreateArticle(
            Guid.Parse($"{index:x8}-0000-0000-0000-000000000000"), workspaceId, Guid.NewGuid(),
            $"Root {index}", "# Private", ownerId, now)).ToArray();
        var earlier = KnowledgeNode.CreateArticle(
            Guid.Parse("ffffffff-0000-0000-0000-000000000000"), workspaceId, Guid.NewGuid(),
            "Earlier", "", ownerId, now.AddTicks(-10));
        db.KnowledgeNodes.AddRange(roots.Append(earlier));
        await db.SaveChangesAsync();
        var parent = roots[^1];

        var child = Assert.IsType<Article>((await service.CreateAsync(workspace, "Child", "Initial", parent.Id)).Article);
        var sibling = Assert.IsType<Article>((await service.CreateAsync(workspace, "Sibling", "", parent.Id)).Article);
        var grandchild = Assert.IsType<Article>((await service.CreateAsync(workspace, "Grandchild", "", child.Id)).Article);
        var foreign = Assert.IsType<Article>((await service.CreateAsync(other, "Foreign", "", null)).Article);
        Assert.Equal(now, child.CreatedAt);
        Assert.Equal(parent.Id, child.ParentId);
        Assert.Equal(ownerId, child.CreatedBy);
        Assert.Equal(1, child.CurrentRevision.Version);
        Assert.Equal(child, (await service.GetAsync(workspace, child.Id)).Article);

        var ineligible = new[]
        {
            Assert.IsType<Article>((await service.CreateAsync(workspace, "Inactive", "", parent.Id)).Article),
            Assert.IsType<Article>((await service.CreateAsync(workspace, "Unsupported", "", parent.Id)).Article),
            Assert.IsType<Article>((await service.CreateAsync(workspace, "Uncommitted", "", parent.Id)).Article),
        };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "KnowledgeNodes" SET "Status" = 'Archived' WHERE "Id" = {ineligible[0].Id}
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "KnowledgeNodes" SET "Type" = 'Folder' WHERE "Id" = {ineligible[1].Id}
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "KnowledgeNodes" SET "CurrentRevisionId" = NULL WHERE "Id" = {ineligible[2].Id}
            """);

        var first = Assert.IsType<ArticlePage>((await service.ListAsync(workspace, pageSize: 100)).Page);
        Assert.Equal(100, first.Items.Count);
        Assert.Equal(earlier.Id, first.Items[0].Id);
        Assert.Equal(parent.Id, first.Items[1].Id);
        Assert.True(first.Items[1].HasChildren);
        Assert.NotNull(first.NextCursor);
        Assert.Equal(ArticleResultStatus.Updated,
            (await service.UpdateAsync(workspace, roots[1].Id, 1, "Edited root", "")).Status);
        var updated = Assert.IsType<Article>((await service.UpdateAsync(workspace, child.Id, 1, "Edited", "New")).Article);
        Assert.Equal(child.ParentId, updated.ParentId);
        Assert.Equal(2, updated.CurrentRevision.Version);
        Assert.Equal("Initial", await db.KnowledgeRevisions
            .Where(revision => revision.WorkspaceId == workspaceId && revision.NodeId == child.Id && revision.Version == 1)
            .Select(revision => revision.ContentMarkdown)
            .SingleAsync());
        var second = Assert.IsType<ArticlePage>((await service.ListAsync(
            workspace, pageSize: 100, cursor: first.NextCursor)).Page);
        Assert.Equal(new[] { earlier.Id }.Concat(roots.Reverse().Select(node => node.Id)),
            first.Items.Concat(second.Items).Select(item => item.Id));
        Assert.Equal("Edited root", Assert.Single(second.Items, item => item.Id == roots[1].Id).Title);
        Assert.Null(second.NextCursor);

        var children = Assert.IsType<ArticlePage>((await service.ListAsync(workspace, parent.Id, 1)).Page);
        var continuation = Assert.IsType<ArticlePage>((await service.ListAsync(
            workspace, parent.Id, 1, children.NextCursor)).Page);
        Assert.NotNull(children.NextCursor);
        Assert.Null(continuation.NextCursor);
        var directChildren = children.Items.Concat(continuation.Items).ToArray();
        Assert.Equal(new[] { child.Id, sibling.Id }.Order(), directChildren.Select(item => item.Id));
        var childSummary = Assert.Single(directChildren, item => item.Id == child.Id);
        Assert.Equal(updated.CurrentRevision.Id, childSummary.CurrentRevisionId);
        Assert.Equal(2, childSummary.CurrentRevisionVersion);
        Assert.Equal("Edited", childSummary.Title);
        Assert.True(childSummary.HasChildren);
        Assert.Equal(grandchild.Id, Assert.Single((await service.ListAsync(workspace, child.Id)).Page!.Items).Id);
        var empty = Assert.IsType<ArticlePage>((await service.ListAsync(workspace, sibling.Id)).Page);
        Assert.Empty(empty.Items);
        Assert.Null(empty.NextCursor);

        foreach (var unavailable in ineligible.Select(article => article.Id).Append(foreign.Id).Append(Guid.NewGuid()))
        {
            Assert.Equal(ArticleResultStatus.NotFound, (await service.ListAsync(workspace, unavailable)).Status);
            Assert.Equal(ArticleResultStatus.NotFound, (await service.CreateAsync(workspace, "Rejected", "", unavailable)).Status);
            Assert.Equal(ArticleResultStatus.NotFound, (await service.GetAsync(workspace, unavailable)).Status);
            Assert.Equal(ArticleResultStatus.NotFound,
                (await service.UpdateAsync(workspace, unavailable, 1, "Rejected", "")).Status);
        }

        foreach (var result in new[]
        {
            await service.ListAsync(other, pageSize: 100, cursor: first.NextCursor),
            await service.ListAsync(workspace, parent.Id, 100, first.NextCursor),
            await service.ListAsync(workspace, pageSize: 99, cursor: first.NextCursor),
            await service.ListAsync(workspace, cursor: new string('a', 2049)),
        })
        {
            Assert.Equal(ArticleResultStatus.ValidationFailed, result.Status);
            Assert.Equal("cursor", Assert.Single(result.Errors!).Key);
        }

        Assert.Equal("pageSize", Assert.Single((await service.ListAsync(workspace, pageSize: 101)).Errors!).Key);
        Assert.Equal(foreign.Id, Assert.Single((await service.ListAsync(other)).Page!.Items).Id);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "KnowledgeNodes" SET "Status" = 'Archived'
            WHERE "WorkspaceId" = {workspaceId} AND "Id" = {parent.Id}
            """);
        Assert.Equal(ArticleResultStatus.NotFound,
            (await service.ListAsync(workspace, parent.Id, 1, children.NextCursor)).Status);
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task NestedCreate_PointerFailureRollsBackNodeAndInitialRevision(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(db);
        var clock = new FixedTimeProvider(DateTimeOffset.UtcNow);
        var service = new ArticleService(db, new StubWorkspaceContext(workspaceId, ownerId), clock);
        var workspaces = new WorkspaceService(db, new StubActorContext(ownerId, workspaceId), clock);
        var workspace = Assert.IsType<AuthorizedWorkspaceContext>(await workspaces.AuthorizeSelectionAsync(workspaceId));
        var parent = Assert.IsType<Article>((await service.CreateAsync(workspace, "Parent", "", null)).Article);
        await database.CreatePointerFailureTriggerAsync();

        await Assert.ThrowsAsync<DbUpdateException>(() => service.CreateAsync(workspace, "Child", "Content", parent.Id));

        Assert.Equal(parent.Id, Assert.Single(await db.KnowledgeNodes.AsNoTracking().ToListAsync()).Id);
        Assert.Equal(parent.CurrentRevision.Id,
            Assert.Single(await db.KnowledgeRevisions.AsNoTracking().ToListAsync()).Id);
        Assert.DoesNotContain(db.ChangeTracker.Entries(), entry => entry.State == EntityState.Added);
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task Lifecycle_PreservesHistoryConcurrencyAndWorkspaceIsolation(
        PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var (ownerId, workspaceId, otherWorkspaceId) = await SeedWorkspacesAsync(database.Context);
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 9, 1, 12, 0, 0, TimeSpan.Zero));
        var service = new ArticleService(
            database.Context,
            new StubWorkspaceContext(workspaceId, ownerId),
            clock);

        var created = await service.CreateAsync(" Article ", "# Initial\n");

        Assert.Equal(ArticleResultStatus.Created, created.Status);
        Assert.NotNull(created.Article);
        Assert.Equal(1, created.Article.CurrentRevision.Version);
        Assert.Equal("Article", created.Article.CurrentRevision.Title);

        database.Context.ChangeTracker.Clear();
        var found = await service.GetAsync(created.Article.Id);
        Assert.Equal(created.Article, found.Article);

        clock.Advance(TimeSpan.FromMinutes(1));
        var updated = await service.UpdateAsync(
            created.Article.Id,
            expectedRevisionVersion: 1,
            "Updated",
            "# Updated\n");

        Assert.Equal(ArticleResultStatus.Updated, updated.Status);
        Assert.Equal(2, updated.Article?.CurrentRevision.Version);
        Assert.Equal(2, await database.Context.KnowledgeRevisions
            .CountAsync(revision => revision.NodeId == created.Article.Id));
        Assert.Equal("# Initial\n", await database.Context.KnowledgeRevisions
            .Where(revision => revision.NodeId == created.Article.Id && revision.Version == 1)
            .Select(revision => revision.ContentMarkdown)
            .SingleAsync());

        var stale = await service.UpdateAsync(
            created.Article.Id,
            expectedRevisionVersion: 1,
            "Stale",
            "Stale");
        Assert.Equal(ArticleResultStatus.RevisionConflict, stale.Status);
        Assert.Equal(2, stale.CurrentRevisionVersion);
        Assert.Equal(2, await database.Context.KnowledgeRevisions
            .CountAsync(revision => revision.NodeId == created.Article.Id));

        var invalidActorService = new ArticleService(
            database.Context,
            new StubWorkspaceContext(workspaceId, Guid.NewGuid()),
            clock);
        await Assert.ThrowsAsync<DbUpdateException>(() => invalidActorService.UpdateAsync(
            created.Article.Id,
            expectedRevisionVersion: 2,
            "Invalid actor",
            "Invalid actor"));
        Assert.Equal(2, await database.Context.KnowledgeRevisions
            .CountAsync(revision => revision.NodeId == created.Article.Id));
        Assert.Equal(2, await database.Context.KnowledgeNodes
            .Where(node => node.Id == created.Article.Id)
            .Select(node => node.CurrentRevision!.Version)
            .SingleAsync());

        var otherWorkspaceService = new ArticleService(
            database.Context,
            new StubWorkspaceContext(otherWorkspaceId, ownerId),
            clock);
        Assert.Equal(
            ArticleResultStatus.NotFound,
            (await otherWorkspaceService.GetAsync(created.Article.Id)).Status);
        Assert.Equal(
            ArticleResultStatus.NotFound,
            (await otherWorkspaceService.UpdateAsync(
                created.Article.Id,
                2,
                "Guessed",
                "Guessed")).Status);
        Assert.Equal(2, await database.Context.KnowledgeRevisions
            .CountAsync(revision => revision.NodeId == created.Article.Id));
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task FailedPointerUpdate_RollsBackNewRevision(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(database.Context);
        var service = new ArticleService(
            database.Context,
            new StubWorkspaceContext(workspaceId, ownerId),
            new FixedTimeProvider(DateTimeOffset.UtcNow));
        var created = await service.CreateAsync("Article", "Initial");
        database.Context.ChangeTracker.Clear();
        await database.CreatePointerFailureTriggerAsync();

        await Assert.ThrowsAsync<DbUpdateException>(() => service.CreateAsync("Failed", "Failed"));
        database.Context.ChangeTracker.Clear();
        Assert.Equal(1, await database.Context.KnowledgeNodes.CountAsync());
        Assert.Equal(1, await database.Context.KnowledgeRevisions.CountAsync());

        await Assert.ThrowsAnyAsync<DbException>(() => service.UpdateAsync(
            created.Article!.Id,
            1,
            "Updated",
            "Updated"));

        database.Context.ChangeTracker.Clear();
        Assert.Equal(1, await database.Context.KnowledgeRevisions
            .CountAsync(revision => revision.NodeId == created.Article!.Id));
        Assert.Equal(1, await database.Context.KnowledgeNodes
            .Where(node => node.Id == created.Article!.Id)
            .Select(node => node.CurrentRevision!.Version)
            .SingleAsync());
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task ConcurrentUpdates_CommitExactlyOneRevision(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(database.Context);
        var initialService = new ArticleService(
            database.Context,
            new StubWorkspaceContext(workspaceId, ownerId),
            new FixedTimeProvider(DateTimeOffset.UtcNow));
        var created = await initialService.CreateAsync("Article", "Initial");
        database.Context.ChangeTracker.Clear();

        var gate = new ConcurrentReadGate();
        await using var firstContext = database.CreateContext(gate);
        await using var secondContext = database.CreateContext(gate);
        var firstService = new ArticleService(
            firstContext,
            new StubWorkspaceContext(workspaceId, ownerId),
            new FixedTimeProvider(DateTimeOffset.UtcNow));
        var secondService = new ArticleService(
            secondContext,
            new StubWorkspaceContext(workspaceId, ownerId),
            new FixedTimeProvider(DateTimeOffset.UtcNow));

        var results = await Task.WhenAll(
            firstService.UpdateAsync(created.Article!.Id, 1, "First", "First"),
            secondService.UpdateAsync(created.Article.Id, 1, "Second", "Second"));

        Assert.Single(results, result => result.Status == ArticleResultStatus.Updated);
        var conflict = Assert.Single(
            results,
            result => result.Status == ArticleResultStatus.RevisionConflict);
        Assert.Equal(2, conflict.CurrentRevisionVersion);
        database.Context.ChangeTracker.Clear();
        Assert.Equal(2, await database.Context.KnowledgeRevisions
            .CountAsync(revision => revision.NodeId == created.Article.Id));
        Assert.Equal(2, await database.Context.KnowledgeNodes
            .Where(node => node.Id == created.Article.Id)
            .Select(node => node.CurrentRevision!.Version)
            .SingleAsync());
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task CancellationDuringMutation_RollsBackCreateAndUpdate(
        PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(database.Context);
        var workspaceContext = new StubWorkspaceContext(workspaceId, ownerId);
        var clock = new FixedTimeProvider(DateTimeOffset.UtcNow);

        using var createCancellation = new CancellationTokenSource();
        await using (var createContext = database.CreateContext(
            new CancelPointerUpdateInterceptor(createCancellation)))
        {
            var createService = new ArticleService(createContext, workspaceContext, clock);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => createService.CreateAsync(
                "Canceled create",
                "Canceled create",
                createCancellation.Token));
        }

        database.Context.ChangeTracker.Clear();
        Assert.Empty(await database.Context.KnowledgeNodes.ToListAsync());
        Assert.Empty(await database.Context.KnowledgeRevisions.ToListAsync());

        var service = new ArticleService(database.Context, workspaceContext, clock);
        var created = await service.CreateAsync("Article", "Initial");
        database.Context.ChangeTracker.Clear();

        using var updateCancellation = new CancellationTokenSource();
        await using (var updateContext = database.CreateContext(
            new CancelPointerUpdateInterceptor(updateCancellation)))
        {
            var updateService = new ArticleService(updateContext, workspaceContext, clock);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updateService.UpdateAsync(
                created.Article!.Id,
                1,
                "Canceled update",
                "Canceled update",
                updateCancellation.Token));
        }

        database.Context.ChangeTracker.Clear();
        Assert.Single(await database.Context.KnowledgeRevisions
            .Where(revision => revision.NodeId == created.Article!.Id)
            .ToListAsync());
        Assert.Equal(1, await database.Context.KnowledgeNodes
            .Where(node => node.Id == created.Article!.Id)
            .Select(node => node.CurrentRevision!.Version)
            .SingleAsync());
    }

    [Fact]
    public async Task ValidationAndCancellation_DoNotWrite()
    {
        await using var database = await TestDatabase.CreateAsync(PersistenceProvider.Sqlite);
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(database.Context);
        var service = new ArticleService(
            database.Context,
            new StubWorkspaceContext(workspaceId, ownerId),
            new FixedTimeProvider(DateTimeOffset.UtcNow));

        var invalid = await service.CreateAsync(" ", null);
        Assert.Equal(ArticleResultStatus.ValidationFailed, invalid.Status);
        Assert.Equal(["contentMarkdown", "title"], invalid.Errors!.Keys.Order());
        Assert.Empty(await database.Context.KnowledgeNodes.ToListAsync());

        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.GetAsync(Guid.NewGuid(), cancellation.Token));
    }

    private static async Task<(Guid OwnerId, Guid WorkspaceId, Guid OtherWorkspaceId)>
        SeedWorkspacesAsync(KnowledgeDbContext context)
    {
        var now = DateTimeOffset.UtcNow;
        var owner = new User(Guid.NewGuid(), "Owner", now);
        var workspace = new Workspace(Guid.NewGuid(), "Primary", owner.Id, now);
        var otherWorkspace = new Workspace(Guid.NewGuid(), "Other", owner.Id, now);
        context.AddRange(
            owner,
            workspace,
            otherWorkspace,
            new Membership(workspace.Id, owner.Id, MembershipRole.Owner, now),
            new Membership(otherWorkspace.Id, owner.Id, MembershipRole.Owner, now));
        await context.SaveChangesAsync();
        return (owner.Id, workspace.Id, otherWorkspace.Id);
    }

    private sealed record StubWorkspaceContext(Guid WorkspaceId, Guid ActorId) : IWorkspaceContext;

    private sealed record StubActorContext(Guid ActorId, Guid DefaultWorkspaceId) : ITrustedActorContext;

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;

        public void Advance(TimeSpan duration) => utcNow += duration;
    }

    private sealed class ConcurrentReadGate : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _bothReadersArrived = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private int _readerCount;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("KnowledgeNodes", StringComparison.Ordinal) &&
                Interlocked.Increment(ref _readerCount) <= 2)
            {
                if (Volatile.Read(ref _readerCount) == 2)
                {
                    _bothReadersArrived.TrySetResult();
                }

                await _bothReadersArrived.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }

    private sealed class CancelPointerUpdateInterceptor(CancellationTokenSource cancellation)
        : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            CancelAtPointerUpdate(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            CancelAtPointerUpdate(command);
            return ValueTask.FromResult(result);
        }

        private void CancelAtPointerUpdate(DbCommand command)
        {
            if (command.CommandText.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("KnowledgeNodes", StringComparison.Ordinal) &&
                command.CommandText.Contains("CurrentRevisionId", StringComparison.Ordinal))
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            }
        }
    }

    private sealed class TestDatabase(
        KnowledgeDbContext context,
        PersistenceProvider provider,
        string connectionString,
        string? sqlitePath) : IAsyncDisposable
    {
        public KnowledgeDbContext Context { get; } = context;

        public static async Task<TestDatabase> CreateAsync(PersistenceProvider provider)
        {
            KnowledgeDbContext context;
            string connectionString;
            string? sqlitePath = null;
            if (provider == PersistenceProvider.Sqlite)
            {
                sqlitePath = Path.Combine(Path.GetTempPath(), $"articles-{Guid.NewGuid():N}.db");
                connectionString = $"Data Source={sqlitePath};Foreign Keys=True;Default Timeout=30";
                var options = new DbContextOptionsBuilder<SqliteKnowledgeDbContext>()
                    .UseSqlite(connectionString)
                    .Options;
                context = new SqliteKnowledgeDbContext(options);
            }
            else
            {
                connectionString = Environment.GetEnvironmentVariable("KNOWLEDGE_TEST_POSTGRES")!;
                Assert.False(string.IsNullOrWhiteSpace(connectionString),
                    "scripts/verify.sh --integration configures PostgreSQL.");
                var options = new DbContextOptionsBuilder<PostgreSqlKnowledgeDbContext>()
                    .UseNpgsql(connectionString)
                    .Options;
                context = new PostgreSqlKnowledgeDbContext(options);
                await context.Database.EnsureDeletedAsync();
            }

            await context.Database.MigrateAsync();
            return new TestDatabase(context, provider, connectionString, sqlitePath);
        }

        public KnowledgeDbContext CreateContext(params IInterceptor[] interceptors)
        {
            if (provider == PersistenceProvider.Sqlite)
            {
                var options = new DbContextOptionsBuilder<SqliteKnowledgeDbContext>()
                    .UseSqlite(connectionString)
                    .AddInterceptors(interceptors)
                    .Options;
                return new SqliteKnowledgeDbContext(options);
            }

            var postgreSqlOptions = new DbContextOptionsBuilder<PostgreSqlKnowledgeDbContext>()
                .UseNpgsql(connectionString)
                .AddInterceptors(interceptors)
                .Options;
            return new PostgreSqlKnowledgeDbContext(postgreSqlOptions);
        }

        public Task CreatePointerFailureTriggerAsync() => Context.Database.IsSqlite()
            ? Context.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER FailArticlePointerUpdate
                BEFORE UPDATE OF "CurrentRevisionId" ON "KnowledgeNodes"
                BEGIN
                    SELECT RAISE(ABORT, 'forced pointer failure');
                END;
                """)
            : Context.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION fail_article_pointer_update() RETURNS trigger AS $trigger$
                BEGIN
                    RAISE EXCEPTION 'forced pointer failure';
                END;
                $trigger$ LANGUAGE plpgsql;
                CREATE TRIGGER fail_article_pointer_update
                BEFORE UPDATE OF "CurrentRevisionId" ON "KnowledgeNodes"
                FOR EACH ROW EXECUTE FUNCTION fail_article_pointer_update();
                """);

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            if (sqlitePath is not null)
            {
                File.Delete(sqlitePath);
            }
        }
    }
}
