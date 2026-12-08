using System.Data.Common;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Knowledge.Features;
using Knowledge.Server.Workspaces.Domain;
using Knowledge.Server.Workspaces.Features;
using Microsoft.EntityFrameworkCore;

namespace Knowledge.Server.IntegrationTests;

public sealed partial class ArticleServiceTests
{
    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task RevisionRestore_RecordsTheRestoringActorAndRollsBackOnPointerFailure(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var db = database.Context;
        var (ownerId, workspaceId, otherWorkspaceId) = await SeedWorkspacesAsync(db);
        var initialTime = new DateTimeOffset(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(initialTime);
        var legacy = new StubWorkspaceContext(workspaceId, ownerId);
        var service = new ArticleService(db, legacy, clock);
        var workspaces = new WorkspaceService(db, new StubActorContext(ownerId, workspaceId), clock);
        var workspace = Assert.IsType<AuthorizedWorkspaceContext>(await workspaces.AuthorizeSelectionAsync(workspaceId));
        var other = Assert.IsType<AuthorizedWorkspaceContext>(await workspaces.AuthorizeSelectionAsync(otherWorkspaceId));

        var author = new User(Guid.NewGuid(), "Original author", initialTime);
        var node = KnowledgeNode.CreateArticle(
            Guid.NewGuid(), workspaceId, Guid.NewGuid(), "Original", "**Exact**\r\n", author.Id, initialTime);
        db.AddRange(author, node);
        await db.SaveChangesAsync();
        var original = Assert.IsType<ArticleRevision>((await service.GetAsync(workspace, node.Id)).Article?.CurrentRevision);
        var edited = Assert.IsType<ArticleRevision>(
            (await service.UpdateAsync(workspace, node.Id, 1, "Edited", "New content")).Article?.CurrentRevision);
        Assert.Equal(ArticleResultStatus.NotFound,
            (await service.RestoreRevisionAsync(other, node.Id, original.Id, 2)).Status);
        Assert.Equal(ArticleResultStatus.RevisionNotFound,
            (await service.RestoreRevisionAsync(workspace, node.Id, Guid.NewGuid(), 2)).Status);
        Assert.Null(await service.GetRevisionAsync(other, node.Id, original.Id));
        Assert.Equal(ArticleResultStatus.NotFound, (await service.ListRevisionsAsync(other, node.Id)).Status);

        clock.Advance(TimeSpan.FromMinutes(1));
        var restored = Assert.IsType<Article>(
            (await service.RestoreRevisionAsync(workspace, node.Id, original.Id, 2)).Article);
        Assert.Equal(author.Id, restored.CreatedBy);
        Assert.Equal(ownerId, restored.CurrentRevision.CreatedBy);
        Assert.Equal(initialTime.AddMinutes(1), restored.CurrentRevision.CreatedAt);
        Assert.Equal(original.Title, restored.CurrentRevision.Title);
        Assert.Equal(original.ContentMarkdown, restored.CurrentRevision.ContentMarkdown);
        Assert.Equal(3, restored.CurrentRevision.Version);
        Assert.Equal(1, restored.StructureVersion);
        Assert.Equal(original, await service.GetRevisionAsync(workspace, node.Id, original.Id));

        await database.CreatePointerFailureTriggerAsync();
        await Assert.ThrowsAnyAsync<DbException>(() =>
            service.RestoreRevisionAsync(workspace, node.Id, edited.Id, 3));

        Assert.Equal(restored, (await service.GetAsync(workspace, node.Id)).Article);
        var page = Assert.IsType<ArticleRevisionPage>((await service.ListRevisionsAsync(workspace, node.Id)).Page);
        Assert.Equal(new[] { restored.CurrentRevision, edited, original }, page.Items);
        Assert.Equal(3, await db.KnowledgeRevisions.CountAsync(revision => revision.NodeId == node.Id));
        Assert.DoesNotContain(db.ChangeTracker.Entries<KnowledgeRevision>(), entry => entry.Entity.Version == 4);
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task RevisionRestore_CompetesWithEditUsingTheSameExpectedVersion(PersistenceProvider provider)
    {
        await using var database = await TestDatabase.CreateAsync(provider);
        var (ownerId, workspaceId, _) = await SeedWorkspacesAsync(database.Context);
        var legacy = new StubWorkspaceContext(workspaceId, ownerId);
        var clock = new FixedTimeProvider(DateTimeOffset.UtcNow);
        var service = new ArticleService(database.Context, legacy, clock);
        var workspaces = new WorkspaceService(database.Context, new StubActorContext(ownerId, workspaceId), clock);
        var workspace = Assert.IsType<AuthorizedWorkspaceContext>(await workspaces.AuthorizeSelectionAsync(workspaceId));
        var created = Assert.IsType<Article>((await service.CreateAsync(workspace, "Original", "Initial", null)).Article);
        var edited = Assert.IsType<Article>((await service.UpdateAsync(workspace, created.Id, 1, "Intervening", "")).Article);

        var gate = new ConcurrentConnectionGate();
        await using var restoreContext = database.CreateContext(gate);
        await using var editContext = database.CreateContext(gate);
        var restoreService = new ArticleService(restoreContext, legacy, clock);
        var editService = new ArticleService(editContext, legacy, clock);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var results = await Task.WhenAll(
            restoreService.RestoreRevisionAsync(workspace, created.Id, created.CurrentRevision.Id, 2, timeout.Token),
            editService.UpdateAsync(workspace, created.Id, 2, "Competing edit", "Last", timeout.Token));

        var winner = Assert.IsType<Article>(Assert.Single(results, result => result.Status == ArticleResultStatus.Updated).Article);
        var conflict = Assert.Single(results, result => result.Status == ArticleResultStatus.RevisionConflict);
        Assert.Equal(3, conflict.CurrentRevisionVersion);
        Assert.Equal(3, winner.CurrentRevision.Version);
        Assert.Equal(winner, (await service.GetAsync(workspace, created.Id)).Article);
        var history = Assert.IsType<ArticleRevisionPage>((await service.ListRevisionsAsync(workspace, created.Id)).Page);
        Assert.Equal(new[] { winner.CurrentRevision, edited.CurrentRevision, created.CurrentRevision }, history.Items);
    }
}
