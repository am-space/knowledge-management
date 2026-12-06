using System.Data.Common;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Knowledge.Features;
using Knowledge.Server.Search.Features;
using Knowledge.Server.Workspaces.Domain;
using Knowledge.Server.Workspaces.Features;
using Knowledge.Server.Workspaces.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SQLitePCL;

namespace Knowledge.Server.IntegrationTests;

public sealed class KnowledgeMigrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitialRevisionFailure_PreservesTrackedInsertsForRetry(
        bool useAmbientTransaction)
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"knowledge-retry-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<SqliteKnowledgeDbContext>()
                .UseSqlite($"Data Source={databasePath};Foreign Keys=True")
                .Options;
            await using var context = new SqliteKnowledgeDbContext(options);
            await context.Database.MigrateAsync();
            await using var ambientTransaction = useAmbientTransaction
                ? await context.Database.BeginTransactionAsync()
                : null;

            var now = DateTimeOffset.UtcNow;
            var owner = new User(Guid.NewGuid(), "Local owner", now);
            var workspace = new Workspace(Guid.NewGuid(), "Personal", owner.Id, now);
            var node = KnowledgeNode.CreateArticle(
                Guid.NewGuid(),
                workspace.Id,
                Guid.NewGuid(),
                "Article",
                "Content",
                owner.Id,
                now);

            context.AddRange(owner, workspace, node);
            await context.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER FailCurrentRevisionUpdate
                BEFORE UPDATE OF "CurrentRevisionId" ON "KnowledgeNodes"
                BEGIN
                    SELECT RAISE(ABORT, 'forced second-phase failure');
                END;
                """);

            await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
            Assert.All(
                context.ChangeTracker.Entries().Where(entry =>
                    entry.Entity is User or Workspace or KnowledgeNode or KnowledgeRevision),
                entry => Assert.Equal(EntityState.Added, entry.State));

            await context.Database.ExecuteSqlRawAsync("DROP TRIGGER FailCurrentRevisionUpdate;");
            await context.SaveChangesAsync();
            if (ambientTransaction is not null)
            {
                await ambientTransaction.CommitAsync();
            }

            Assert.Single(await context.KnowledgeNodes.ToListAsync());
            Assert.Single(await context.KnowledgeRevisions.ToListAsync());
        }
        finally
        {
            File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task Sqlite_ArticleDataSurvivesUpgradeAndConstraintsAreEnforced()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"knowledge-migration-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<SqliteKnowledgeDbContext>()
                .UseSqlite($"Data Source={databasePath};Foreign Keys=True")
                .Options;
            await using var context = new SqliteKnowledgeDbContext(options);

            await VerifyMigratedModel(context);
        }
        finally
        {
            File.Delete(databasePath);
        }
    }

    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task PostgreSql_ArticleDataSurvivesUpgradeAndConstraintsAreEnforced()
    {
        var connectionString = Environment.GetEnvironmentVariable("KNOWLEDGE_TEST_POSTGRES");
        Assert.False(
            string.IsNullOrWhiteSpace(connectionString),
            "Set KNOWLEDGE_TEST_POSTGRES to an isolated PostgreSQL test database. scripts/verify.sh --integration configures it automatically.");

        var options = new DbContextOptionsBuilder<PostgreSqlKnowledgeDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        await using var context = new PostgreSqlKnowledgeDbContext(options);
        await context.Database.EnsureDeletedAsync();

        await VerifyMigratedModel(context);
    }

    private static async Task VerifyMigratedModel(KnowledgeDbContext context)
    {
        var milestoneOne = context.Database.GetMigrations()
            .Single(name => name.EndsWith("_InitialKnowledgeSchema", StringComparison.Ordinal));
        await context.Database.MigrateAsync(milestoneOne);
        Assert.Equal([milestoneOne], await context.Database.GetAppliedMigrationsAsync());

        var now = new DateTimeOffset(2026, 8, 31, 12, 0, 0, TimeSpan.Zero);
        var owner = new User(LocalWorkspaceContext.OwnerId, "Local owner", now);
        var workspace = new Workspace(LocalWorkspaceContext.PersonalWorkspaceId, "Personal", owner.Id, now);
        var otherWorkspace = new Workspace(Guid.NewGuid(), "Other", owner.Id, now);
        var membership = new Membership(workspace.Id, owner.Id, MembershipRole.Owner, now);
        var node = KnowledgeNode.CreateArticle(
            Guid.NewGuid(),
            workspace.Id,
            Guid.NewGuid(),
            "First article",
            "# First article\r\n\r\nExact Markdown.  \r\n",
            owner.Id,
            now);

        context.AddRange(owner, workspace, otherWorkspace, membership, node);
        await context.SaveChangesAsync();
        var trusted = new TrustedContext(workspace.Id, owner.Id);
        var articles = new ArticleService(context, trusted, TimeProvider.System);
        var initial = Assert.IsType<Article>((await articles.GetAsync(node.Id)).Article);
        Assert.Equal(ArticleResultStatus.Updated,
            (await articles.UpdateAsync(node.Id, 1, "Edited article", "# Revised\n\nMore Markdown.  \n")).Status);
        var beforeUpgrade = Assert.IsType<Article>((await articles.GetAsync(node.Id)).Article);

        await context.Database.MigrateAsync();
        Assert.Equal(context.Database.GetMigrations(), await context.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.False(context.Database.HasPendingModelChanges());
        await context.Database.MigrateAsync();
        context.ChangeTracker.Clear();

        var storedNode = await context.KnowledgeNodes
            .Include(candidate => candidate.CurrentRevision)
            .SingleAsync(candidate => candidate.Id == node.Id);
        Assert.Equal(2, storedNode.CurrentRevision?.Version);
        Assert.Equal(beforeUpgrade.CurrentRevision.Id, storedNode.CurrentRevisionId);

        var workspaces = new WorkspaceService(context, trusted, TimeProvider.System);
        var scope = Assert.IsType<AuthorizedWorkspaceContext>(await workspaces.AuthorizeSelectionAsync(workspace.Id));
        Assert.Equal(owner.Id, scope.ActorId);
        var workspacesPage = (await workspaces.ListAsync()).Page!;
        Assert.Equal(workspace.Id, workspacesPage.DefaultWorkspaceId);
        Assert.Equal(workspace.Id, Assert.Single(workspacesPage.Items).Id);
        var articlePage = (await articles.ListAsync(scope)).Page!;
        Assert.Null(articlePage.NextCursor);
        var root = Assert.Single(articlePage.Items);
        Assert.Equal(node.Id, root.Id);
        Assert.Equal(workspace.Id, root.WorkspaceId);
        Assert.Null(root.ParentId);
        Assert.Equal(now, root.CreatedAt);
        Assert.Equal(beforeUpgrade.CurrentRevision.Title, root.Title);
        Assert.Equal(beforeUpgrade.CurrentRevision.Version, root.CurrentRevisionVersion);
        Assert.Equal(beforeUpgrade.CurrentRevision.Id, root.CurrentRevisionId);
        Assert.False(root.HasChildren);
        Assert.Equal(beforeUpgrade, (await articles.GetAsync(scope, node.Id)).Article);
        Assert.Equal(beforeUpgrade, (await articles.GetAsync(node.Id)).Article);
        var history = await context.KnowledgeRevisions.AsNoTracking()
            .Where(revision => revision.WorkspaceId == workspace.Id && revision.NodeId == node.Id)
            .OrderBy(revision => revision.Version)
            .Select(revision => new ArticleRevision(revision.Id, revision.Version, revision.Title,
                revision.ContentMarkdown, revision.CreatedAt, revision.CreatedBy))
            .ToListAsync();
        Assert.Equal([initial.CurrentRevision, beforeUpgrade.CurrentRevision], history);

        var search = new ArticleSearchService(context);
        var hit = Assert.Single((await search.SearchAsync(scope, "more markdown")).Page!.Items);
        Assert.Equal(node.Id, hit.Id);
        Assert.Equal(beforeUpgrade.CurrentRevision.Id, hit.RevisionId);
        Assert.Contains("More Markdown", hit.Excerpt, StringComparison.Ordinal);
        Assert.Empty((await search.SearchAsync(scope, "exact markdown")).Page!.Items);

        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "KnowledgeNodes" SET "CurrentRevisionId" = {initial.CurrentRevision.Id}
                WHERE "WorkspaceId" = {workspace.Id} AND "Id" = {node.Id}
                """);
            var previousHit = Assert.Single((await search.SearchAsync(scope, "exact markdown")).Page!.Items);
            Assert.Equal(initial.CurrentRevision.Id, previousHit.RevisionId);
            Assert.Empty((await search.SearchAsync(scope, "more markdown")).Page!.Items);
            await transaction.RollbackAsync();
        }
        Assert.Equal(hit, Assert.Single((await search.SearchAsync(scope, "more markdown")).Page!.Items));
        Assert.Empty((await search.SearchAsync(scope, "exact markdown")).Page!.Items);

        context.Entry(storedNode.CurrentRevision!).Property(revision => revision.Title).CurrentValue =
            "Mutated";
        await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();

        var nextVersion = beforeUpgrade.CurrentRevision.Version + 1;
        var crossWorkspaceRevision = await Assert.ThrowsAnyAsync<DbException>(() => context.Database.ExecuteSqlInterpolatedAsync($$"""
            INSERT INTO "KnowledgeRevisions"
                ("Id", "WorkspaceId", "NodeId", "Version", "Title", "ContentMarkdown", "CreatedAt", "CreatedBy")
            VALUES
                ({{Guid.NewGuid()}}, {{otherWorkspace.Id}}, {{node.Id}}, {{nextVersion}}, 'Cross workspace', 'Invalid', {{now}}, {{owner.Id}})
            """));
        if (context.Database.IsSqlite())
        {
            var failure = Assert.IsType<SqliteException>(crossWorkspaceRevision);
            Assert.Equal(raw.SQLITE_CONSTRAINT_FOREIGNKEY, failure.SqliteExtendedErrorCode);
        }
        else
        {
            var failure = Assert.IsType<PostgresException>(crossWorkspaceRevision);
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, failure.SqlState);
            Assert.Equal("FK_KnowledgeRevisions_KnowledgeNodes_WorkspaceId_NodeId", failure.ConstraintName);
        }

        // Workspace filters protect reads; relational constraints also reject a cross-workspace pointer.
        var foreignNode = KnowledgeNode.CreateArticle(
            Guid.NewGuid(), otherWorkspace.Id, Guid.NewGuid(), "Foreign", "Private", owner.Id, now);
        context.Add(foreignNode);
        await context.SaveChangesAsync();
        await Assert.ThrowsAnyAsync<DbException>(() => context.Database.ExecuteSqlInterpolatedAsync($$"""
            UPDATE "KnowledgeNodes"
            SET "CurrentRevisionId" = {{foreignNode.CurrentRevisionId}}
            WHERE "Id" = {{node.Id}} AND "WorkspaceId" = {{workspace.Id}}
            """));
        Assert.Equal(beforeUpgrade.CurrentRevision.Id, await context.KnowledgeNodes
            .Where(candidate => candidate.Id == node.Id && candidate.WorkspaceId == workspace.Id)
            .Select(candidate => candidate.CurrentRevisionId)
            .SingleAsync());

        var otherNode = KnowledgeNode.CreateArticle(
            Guid.NewGuid(),
            workspace.Id,
            Guid.NewGuid(),
            "Other article",
            "Other content",
            owner.Id,
            now);
        context.Add(otherNode);
        await context.SaveChangesAsync();

        await Assert.ThrowsAnyAsync<DbException>(() => context.Database.ExecuteSqlInterpolatedAsync($$"""
            UPDATE "KnowledgeNodes"
            SET "CurrentRevisionId" = {{node.CurrentRevisionId}}
            WHERE "Id" = {{otherNode.Id}}
            """));

        foreach (var invalidParent in new[] { otherNode.Id, foreignNode.Id })
        {
            await Assert.ThrowsAnyAsync<DbException>(() => context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "KnowledgeNodes" SET "ParentId" = {invalidParent} WHERE "Id" = {otherNode.Id}
                """));
        }
        Assert.Null(await context.KnowledgeNodes
            .Where(candidate => candidate.WorkspaceId == workspace.Id && candidate.Id == otherNode.Id)
            .Select(candidate => candidate.ParentId)
            .SingleAsync());
    }

    private sealed record TrustedContext(Guid WorkspaceId, Guid ActorId) : IWorkspaceContext, ITrustedActorContext
    {
        public Guid DefaultWorkspaceId => WorkspaceId;
    }
}
