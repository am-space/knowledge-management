using System.Data.Common;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Knowledge.Features;
using Knowledge.Server.Workspaces.Domain;
using Knowledge.Server.Workspaces.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Knowledge.Server.IntegrationTests;

public sealed partial class WorkspaceServiceTests
{
    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task Export_PreservesScopedContentStructureAndProvenance(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var createdAt = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero).AddMicroseconds(123456);
        var changedAt = createdAt.AddMinutes(1);
        var owner = new User(Guid.NewGuid(), "Owner", createdAt);
        var other = new User(Guid.NewGuid(), "Other account", createdAt);
        var workspaceId = Guid.NewGuid();
        var defaultId = Guid.NewGuid();
        var foreignId = Guid.NewGuid();
        db.Users.AddRange(owner, other);
        db.Workspaces.AddRange(
            new Workspace(workspaceId, "Selected", owner.Id, createdAt),
            new Workspace(defaultId, "Default", owner.Id, createdAt),
            new Workspace(foreignId, "Foreign", other.Id, createdAt));
        db.Memberships.AddRange(
            new Membership(workspaceId, owner.Id, MembershipRole.Owner, createdAt),
            new Membership(defaultId, owner.Id, MembershipRole.Owner, createdAt),
            new Membership(foreignId, other.Id, MembershipRole.Owner, createdAt),
            new Membership(foreignId, owner.Id, MembershipRole.Editor, createdAt));
        await db.SaveChangesAsync();

        var originalParent = KnowledgeNode.CreateArticle(Guid.NewGuid(), workspaceId, Guid.NewGuid(),
            "Original root", "", owner.Id, createdAt);
        var archiveRoot = KnowledgeNode.CreateArticle(Guid.NewGuid(), workspaceId, Guid.NewGuid(),
            "Archive root", "Archive me", owner.Id, createdAt);
        const string initialMarkdown = "# Café 🌲\r\n\r\n- first  \n\tindented\r\n";
        const string editedMarkdown = "```json\n{\"a\": \"b\"}\n```  \r\n";
        var initialRevisionId = Guid.NewGuid();
        var child = KnowledgeNode.CreateArticle(Guid.NewGuid(), workspaceId, initialRevisionId,
            "Draft", initialMarkdown, other.Id, createdAt, originalParent.Id);
        var foreign = KnowledgeNode.CreateArticle(Guid.NewGuid(), foreignId, Guid.NewGuid(),
            "Foreign content", "Private Markdown", other.Id, createdAt);
        var foreignTarget = KnowledgeNode.CreateArticle(Guid.NewGuid(), foreignId, Guid.NewGuid(),
            "Foreign target", "Private reference", other.Id, createdAt);
        var folder = KnowledgeNode.CreateArticle(Guid.NewGuid(), workspaceId, Guid.NewGuid(),
            "Unsupported folder", "Folder text", owner.Id, createdAt);
        db.KnowledgeNodes.AddRange(originalParent, archiveRoot, child, foreign, foreignTarget, folder);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var clock = new FixedTimeProvider(changedAt);
        var service = new WorkspaceService(db, new TestActorContext(owner.Id, defaultId), clock);
        var scope = Assert.IsType<AuthorizedWorkspaceContext>(await service.AuthorizeSelectionAsync(workspaceId));
        var articles = new ArticleService(db, scope, clock);
        var hierarchies = new ArticleHierarchyService(db, clock);
        var relations = new ArticleRelationService(db, clock);
        var otherService = new WorkspaceService(db, new TestActorContext(other.Id, foreignId), clock);
        var foreignScope = Assert.IsType<AuthorizedWorkspaceContext>(await otherService.AuthorizeSelectionAsync(foreignId));
        Assert.Equal(ArticleRelationResultStatus.Success,
            (await relations.CreateAsync(foreignScope, foreign.Id, foreignTarget.Id, "depends_on", default)).Status);
        Assert.Equal(ArticleStructureResultStatus.Success,
            (await hierarchies.SetStatusAsync(foreignScope, foreign.Id, KnowledgeNodeStatus.Archived, 1, default)).Status);

        var edit = Assert.IsType<Article>((await articles.UpdateAsync(scope, child.Id, 1, "Final", editedMarkdown)).Article);
        Assert.Equal(ArticleStructureResultStatus.Success,
            (await hierarchies.MoveAsync(scope, child.Id, archiveRoot.Id, 1, default)).Status);
        var dependency = Assert.IsType<ArticleRelation>((await relations.CreateAsync(
            scope, child.Id, originalParent.Id, "depends_on", default)).Relation);
        var symmetric = Assert.IsType<ArticleRelation>((await relations.CreateAsync(
            scope, archiveRoot.Id, originalParent.Id, "relates_to", default)).Relation);
        Assert.Equal(ArticleRelationResultStatus.Success, await relations.RemoveAsync(scope, symmetric.Id, default));
        Assert.Equal(ArticleRelationResultStatus.Success,
            (await relations.CreateAsync(scope, folder.Id, originalParent.Id, "depends_on", default)).Status);
        Assert.Equal(ArticleRelationResultStatus.Success,
            (await relations.CreateAsync(scope, originalParent.Id, folder.Id, "supersedes", default)).Status);
        Assert.Equal(ArticleStructureResultStatus.Success,
            (await hierarchies.SetStatusAsync(scope, folder.Id, KnowledgeNodeStatus.Archived, 1, default)).Status);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "KnowledgeNodes" SET "Type" = 'Folder' WHERE "Id" = {folder.Id} AND "WorkspaceId" = {workspaceId}
            """);
        Assert.Equal(ArticleStructureResultStatus.Success,
            (await hierarchies.SetStatusAsync(scope, archiveRoot.Id, KnowledgeNodeStatus.Archived, 1, default)).Status);
        Assert.Equal(ArticleResultStatus.NotFound, (await articles.GetAsync(scope, child.Id)).Status);

        var export = Assert.IsType<WorkspaceExportDocument>((await service.ExportAsync(workspaceId)).Document);
        Assert.Equal(1, export.FormatVersion);
        Assert.Equal(new WorkspaceExportMetadata(workspaceId, "Selected", createdAt.UtcDateTime, owner.Id), export.Workspace);
        Assert.Equal(new[]
        {
            new WorkspaceExportArticle(originalParent.Id, null, null, originalParent.CurrentRevisionId!.Value,
                "active", 1, createdAt.UtcDateTime, owner.Id),
            new WorkspaceExportArticle(archiveRoot.Id, null, null, archiveRoot.CurrentRevisionId!.Value,
                "archived", 2, createdAt.UtcDateTime, owner.Id),
            new WorkspaceExportArticle(child.Id, archiveRoot.Id, originalParent.Id, edit.CurrentRevision.Id,
                "active", 2, createdAt.UtcDateTime, other.Id),
        }.OrderBy(node => node.Id), export.Articles);
        Assert.Equal(new[]
        {
            new WorkspaceExportRevision(originalParent.CurrentRevisionId!.Value, originalParent.Id, 1,
                "Original root", "", createdAt.UtcDateTime, owner.Id),
            new WorkspaceExportRevision(archiveRoot.CurrentRevisionId!.Value, archiveRoot.Id, 1,
                "Archive root", "Archive me", createdAt.UtcDateTime, owner.Id),
            new WorkspaceExportRevision(initialRevisionId, child.Id, 1, "Draft", initialMarkdown, createdAt.UtcDateTime, other.Id),
            new WorkspaceExportRevision(edit.CurrentRevision.Id, child.Id, 2, "Final", editedMarkdown, changedAt.UtcDateTime, owner.Id),
        }.OrderBy(revision => revision.NodeId).ThenBy(revision => revision.Version), export.Revisions);
        Assert.Equal(new[]
        {
            new WorkspaceExportStructureChange(child.Id, 1, 2, "move", originalParent.Id, archiveRoot.Id,
                null, null, changedAt.UtcDateTime, owner.Id),
            new WorkspaceExportStructureChange(archiveRoot.Id, 1, 2, "archive", null, null,
                "active", "archived", changedAt.UtcDateTime, owner.Id),
        }.OrderBy(change => change.NodeId), export.StructureChanges);
        Assert.Equal(new[]
        {
            new WorkspaceExportRelation(dependency.Id, child.Id, originalParent.Id, "depends_on",
                changedAt.UtcDateTime, owner.Id, null, null),
            new WorkspaceExportRelation(symmetric.Id, symmetric.SourceId, symmetric.TargetId, "relates_to",
                changedAt.UtcDateTime, owner.Id, changedAt.UtcDateTime, owner.Id),
        }.OrderBy(relation => relation.Id), export.Relations);
        var articleIds = export.Articles.Select(article => article.Id).ToHashSet();
        Assert.All(export.Revisions, revision => Assert.Contains(revision.NodeId, articleIds));
        Assert.All(export.StructureChanges, change => Assert.Contains(change.NodeId, articleIds));
        Assert.All(export.Relations, relation =>
        {
            Assert.Contains(relation.SourceId, articleIds);
            Assert.Contains(relation.TargetId, articleIds);
        });

        var empty = Assert.IsType<WorkspaceExportDocument>((await service.ExportAsync(defaultId)).Document);
        Assert.Empty(empty.Articles);
        Assert.Empty(empty.Revisions);
        Assert.Empty(empty.StructureChanges);
        Assert.Empty(empty.Relations);
        Assert.Equal(new WorkspaceExportResult(), await service.ExportAsync(foreignId));
        Assert.Equal(new WorkspaceExportResult(), await service.ExportAsync(Guid.NewGuid()));
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task Export_UsesOneSnapshotWhenAnEditCommitsBetweenReads(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        if (provider == PersistenceProvider.Sqlite)
        {
            // WAL allows the writer to commit while the reader's snapshot is still open.
            await database.Context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL");
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
        var owner = new User(Guid.NewGuid(), "Owner", clock.GetUtcNow());
        database.Context.Users.Add(owner);
        await database.Context.SaveChangesAsync(timeout.Token);
        var actor = new TestActorContext(owner.Id, Guid.NewGuid());
        var writer = new WorkspaceService(database.Context, actor, clock);
        var workspace = Assert.IsType<WorkspaceInfo>((await writer.CreateAsync("Before", timeout.Token)).Workspace);
        var scope = Assert.IsType<AuthorizedWorkspaceContext>(
            await writer.AuthorizeSelectionAsync(workspace.Id, timeout.Token));
        var articles = new ArticleService(database.Context, scope, clock);
        var article = Assert.IsType<Article>((await articles.CreateAsync(scope, "Original", "Before", null, timeout.Token)).Article);
        var overlap = new BeforeExportRevisions(async token =>
        {
            var edit = await articles.UpdateAsync(scope, article.Id, 1, "Edited", "After", token);
            Assert.Equal(ArticleResultStatus.Updated, edit.Status);
            Assert.Equal(WorkspaceResultStatus.Updated, (await writer.RenameAsync(workspace.Id, "After", token)).Status);
        });
        await using var readContext = database.CreateContext(overlap);
        var reader = new WorkspaceService(readContext, actor, clock);

        var first = Assert.IsType<WorkspaceExportDocument>((await reader.ExportAsync(workspace.Id, timeout.Token)).Document);
        Assert.True(overlap.Committed);
        Assert.Equal("Before", first.Workspace.Name);
        Assert.Equal(article.CurrentRevision.Id, Assert.Single(first.Articles).CurrentRevisionId);
        Assert.Equal("Before", Assert.Single(first.Revisions).ContentMarkdown);

        var second = Assert.IsType<WorkspaceExportDocument>((await reader.ExportAsync(workspace.Id, timeout.Token)).Document);
        Assert.Equal("After", second.Workspace.Name);
        Assert.Equal([1, 2], second.Revisions.Select(revision => revision.Version));
        Assert.Equal("After", second.Revisions[^1].ContentMarkdown);
        Assert.Equal(second.Revisions[^1].Id, Assert.Single(second.Articles).CurrentRevisionId);
    }

    private sealed class BeforeExportRevisions(Func<CancellationToken, Task> write) : DbCommandInterceptor
    {
        public bool Committed { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (!Committed && command.CommandText.Contains("FROM \"KnowledgeRevisions\"", StringComparison.Ordinal))
            {
                await write(cancellationToken);
                Committed = true;
            }

            return result;
        }
    }
}
