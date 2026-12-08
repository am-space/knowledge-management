using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Workspaces.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Knowledge.Server.IntegrationTests;

public sealed partial class ArticleEndpointTests
{
    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task ArchiveRoutes_HideTheBranchAndRecoverOnlyEffectivelyActiveArticles(PersistenceProvider provider)
    {
        var failAudit = new FailNextStructureAudit();
        await using var factory = new ArticleApiFactory(provider: provider, saveInterceptor: failAudit);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();
        var workspaceId = LocalWorkspaceContext.PersonalWorkspaceId;
        var path = $"/api/workspaces/{workspaceId:D}/articles";
        var root = await CreateAsync("Root", null);
        var peer = await CreateAsync("visibilityneedle", null);
        var branch = await CreateAsync("Branch", root);
        var archivedChild = await CreateAsync("Independently archived", branch);
        var article = await CreateAsync("Editable", root);
        var articlePath = $"{path}/{article:D}";

        using var initial = await ReadJsonAsync(await client.GetAsync(articlePath));
        var initialRevision = CurrentRevision(initial).GetProperty("id").GetGuid();
        const string editedMarkdown = "# visibilityneedle\r\n";
        using var edited = await ReadJsonAsync(await client.PutAsJsonAsync(articlePath,
            new { expectedRevisionVersion = 1, title = "Edited", contentMarkdown = editedMarkdown }));
        var editedRevision = CurrentRevision(edited).GetProperty("id").GetGuid();
        using var firstSearch = await ReadJsonAsync(await client.GetAsync($"{path}/search?q=visibilityneedle&pageSize=1"));
        Assert.Equal(peer, ItemId(Assert.Single(firstSearch.RootElement.GetProperty("items").EnumerateArray())));
        Assert.Equal(JsonValueKind.String, firstSearch.RootElement.GetProperty("nextCursor").ValueKind);

        await AssertStatusAsync(archivedChild, "archived", 1, 2);
        await AssertStatusAsync(archivedChild, "archived", 2, 2);
        using var failed = await AssertProblemAsync(await StatusAsync(archivedChild, "active", 1),
            HttpStatusCode.Conflict, "urn:knowledge:problem:structure-conflict");
        Assert.Equal(2, failed.RootElement.GetProperty("currentStructureVersion").GetInt32());

        failAudit.Armed = true;
        using var rejected = await StatusAsync(root, "archived", 1);
        Assert.Equal(HttpStatusCode.InternalServerError, rejected.StatusCode);
        using var stillVisible = await ReadJsonAsync(await client.GetAsync(articlePath));
        Assert.Equal(editedRevision, CurrentRevision(stillVisible).GetProperty("id").GetGuid());
        await AssertStatusAsync(root, "archived", 1, 2);
        await AssertStatusAsync(root, "archived", 2, 2);

        foreach (var response in new[]
        {
            await client.GetAsync($"{path}/{root:D}"),
            await client.GetAsync(articlePath),
            await client.GetAsync($"{path}/{branch:D}/context"),
            await client.GetAsync($"{path}?parentId={root:D}"),
            await client.GetAsync($"{path}?parentId={branch:D}"),
            await client.GetAsync($"/api/articles/{article:D}"),
            await client.PutAsJsonAsync(articlePath, new { expectedRevisionVersion = 1, title = "Hidden", contentMarkdown = "" }),
            await client.PutAsJsonAsync($"/api/articles/{article:D}",
                new { expectedRevisionVersion = 2, title = "Hidden", contentMarkdown = "" }),
            await client.PostAsJsonAsync(path, new { parentId = branch, title = "Hidden", contentMarkdown = "" }),
        })
        {
            using var problem = await AssertProblemAsync(response, HttpStatusCode.NotFound, "urn:knowledge:problem:article-not-found");
        }

        using var revisionProblem = await AssertProblemAsync(
            await client.GetAsync($"{articlePath}/revisions/{initialRevision:D}"),
            HttpStatusCode.NotFound, "urn:knowledge:problem:revision-not-found");
        using var visibleRoots = await ReadJsonAsync(await client.GetAsync(path));
        Assert.Equal(peer, ItemId(Assert.Single(visibleRoots.RootElement.GetProperty("items").EnumerateArray())));
        using var visibleSearch = await ReadJsonAsync(await client.GetAsync($"{path}/search?q=visibilityneedle&pageSize=1"));
        Assert.Equal(peer, ItemId(Assert.Single(visibleSearch.RootElement.GetProperty("items").EnumerateArray())));
        Assert.Equal(JsonValueKind.Null, visibleSearch.RootElement.GetProperty("nextCursor").ValueKind);

        using var recoveryRoots = await ReadJsonAsync(await client.GetAsync($"{path}/recovery?pageSize=1"));
        var firstRoot = Assert.Single(recoveryRoots.RootElement.GetProperty("items").EnumerateArray());
        var cursor = recoveryRoots.RootElement.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));
        using var otherRoot = await ReadJsonAsync(await client.GetAsync($"{path}/recovery?pageSize=1&cursor={cursor}"));
        var secondRoot = Assert.Single(otherRoot.RootElement.GetProperty("items").EnumerateArray());
        var archivedRoot = Assert.Single(new[] { firstRoot, secondRoot }, item => ItemId(item) == root);
        AssertRecovery(archivedRoot, root, null, "archived", "archived", 2);
        Assert.True(archivedRoot.GetProperty("hasChildren").GetBoolean());
        using var cursorProblem = await AssertProblemAsync(await client.GetAsync($"{path}?pageSize=1&cursor={cursor}"),
            HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");

        using var hiddenChildren = await ReadJsonAsync(await client.GetAsync($"{path}/recovery?parentId={branch:D}"));
        AssertRecovery(Assert.Single(hiddenChildren.RootElement.GetProperty("items").EnumerateArray()),
            archivedChild, branch, "archived", "archived", 2);
        using var hiddenBranch = await ReadJsonAsync(await client.GetAsync($"{path}/{branch:D}/recovery"));
        AssertRecovery(hiddenBranch.RootElement, branch, root, "active", "archived", 1);
        Assert.False(hiddenBranch.RootElement.TryGetProperty("currentRevision", out _));
        foreach (var desired in new[] { "active", "archived" })
        {
            using var blocked = await AssertProblemAsync(await StatusAsync(branch, desired, 1),
                HttpStatusCode.Conflict, "urn:knowledge:problem:article-archived");
        }
        using var blockedMove = await AssertProblemAsync(await client.PutAsJsonAsync($"{path}/{branch:D}/parent",
            new { parentId = (Guid?)null, expectedStructureVersion = 1 }),
            HttpStatusCode.Conflict, "urn:knowledge:problem:article-archived");

        using var anotherWorkspace = await ReadJsonAsync(await client.PostAsJsonAsync("/api/workspaces", new { name = "Other" }));
        var otherId = anotherWorkspace.RootElement.GetProperty("id").GetGuid();
        var otherPath = $"/api/workspaces/{otherId:D}/articles";
        foreach (var response in new[]
        {
            await client.GetAsync($"{otherPath}/{root:D}/recovery"),
            await client.GetAsync($"{otherPath}/recovery?parentId={branch:D}"),
            await client.PutAsJsonAsync($"{otherPath}/{root:D}/status", new { status = "active", expectedStructureVersion = 99 }),
        })
        {
            using var missing = await AssertProblemAsync(response, HttpStatusCode.NotFound, "urn:knowledge:problem:article-not-found");
        }

        using var invalidStatus = await AssertProblemAsync(await StatusAsync(root, "Archived", 2),
            HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
        Assert.True(invalidStatus.RootElement.GetProperty("errors").TryGetProperty("status", out _));
        using var invalidVersion = await AssertProblemAsync(await StatusAsync(root, "active", 0),
            HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
        Assert.True(invalidVersion.RootElement.GetProperty("errors").TryGetProperty("expectedStructureVersion", out _));

        await AssertStatusAsync(root, "active", 2, 3);
        await AssertStatusAsync(root, "active", 3, 3);
        using var reopened = await ReadJsonAsync(await client.GetAsync(articlePath));
        Assert.True(JsonElement.DeepEquals(edited.RootElement, reopened.RootElement));
        using var history = await ReadJsonAsync(await client.GetAsync($"{articlePath}/revisions/{initialRevision:D}"));
        Assert.Equal(initialRevision, history.RootElement.GetProperty("id").GetGuid());
        using var restoredSearch = await ReadJsonAsync(await client.GetAsync($"{path}/search?q=visibilityneedle"));
        var hit = Assert.Single(restoredSearch.RootElement.GetProperty("items").EnumerateArray(), item => ItemId(item) == article);
        Assert.Equal(editedRevision, hit.GetProperty("revisionId").GetGuid());
        using var children = await ReadJsonAsync(await client.GetAsync($"{path}?parentId={root:D}"));
        var restoredBranch = Assert.Single(children.RootElement.GetProperty("items").EnumerateArray(), item => ItemId(item) == branch);
        Assert.False(restoredBranch.GetProperty("hasChildren").GetBoolean());
        using var emptyBranch = await ReadJsonAsync(await client.GetAsync($"{path}?parentId={branch:D}"));
        Assert.Empty(emptyBranch.RootElement.GetProperty("items").EnumerateArray());
        await AssertStatusAsync(archivedChild, "active", 2, 3);
        using var recoveredChild = await ReadJsonAsync(await client.GetAsync($"{path}?parentId={branch:D}"));
        Assert.Equal(archivedChild, ItemId(Assert.Single(recoveredChild.RootElement.GetProperty("items").EnumerateArray())));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        var audit = await db.ArticleStructureChanges.AsNoTracking().OrderBy(row => row.Version).ToListAsync();
        Assert.Equal(4, audit.Count);
        foreach (var id in new[] { root, archivedChild })
        {
            Assert.Collection(audit.Where(row => row.NodeId == id),
                row => AssertStatusChange(row, "archive", KnowledgeNodeStatus.Active, KnowledgeNodeStatus.Archived, 1),
                row => AssertStatusChange(row, "restore", KnowledgeNodeStatus.Archived, KnowledgeNodeStatus.Active, 2));
        }
        Assert.Equal(2, await db.KnowledgeRevisions.CountAsync(revision => revision.NodeId == article));

        async Task<Guid> CreateAsync(string title, Guid? parentId)
        {
            using var response = await client.PostAsJsonAsync(path, new { title, contentMarkdown = "", parentId });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var created = await ReadJsonAsync(response);
            return ItemId(created.RootElement);
        }

        Task<HttpResponseMessage> StatusAsync(Guid id, string status, int expectedStructureVersion) =>
            client.PutAsJsonAsync($"{path}/{id:D}/status", new { status, expectedStructureVersion });

        async Task AssertStatusAsync(Guid id, string status, int token, int version)
        {
            using var response = await StatusAsync(id, status, token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var state = await ReadJsonAsync(response);
            Assert.Equal(id, ItemId(state.RootElement));
            Assert.Equal(status, state.RootElement.GetProperty("status").GetString());
            Assert.Equal(version, state.RootElement.GetProperty("structureVersion").GetInt32());
        }

        void AssertRecovery(JsonElement state, Guid id, Guid? parentId, string status, string effectiveStatus, int version)
        {
            Assert.Equal(id, ItemId(state));
            Assert.Equal(workspaceId, state.GetProperty("workspaceId").GetGuid());
            Assert.Equal(parentId?.ToString("D"), state.GetProperty("parentId").GetString());
            Assert.Equal(status, state.GetProperty("status").GetString());
            Assert.Equal(effectiveStatus, state.GetProperty("effectiveStatus").GetString());
            Assert.Equal(version, state.GetProperty("structureVersion").GetInt32());
        }

        void AssertStatusChange(ArticleStructureChange row, string operation, KnowledgeNodeStatus previous,
            KnowledgeNodeStatus current, int versionBefore)
        {
            Assert.Equal(operation, row.Operation);
            Assert.Equal(previous, row.PreviousStatus);
            Assert.Equal(current, row.Status);
            Assert.Equal(versionBefore, row.PreviousVersion);
            Assert.Equal(versionBefore + 1, row.Version);
            Assert.Equal(workspaceId, row.WorkspaceId);
            Assert.Equal(LocalWorkspaceContext.OwnerId, row.ActorId);
            Assert.Equal(TimeSpan.Zero, row.OccurredAt.Offset);
            Assert.Null(row.PreviousParentId);
            Assert.Null(row.ParentId);
        }

        static Guid ItemId(JsonElement item) => item.GetProperty("id").GetGuid();
    }
}
