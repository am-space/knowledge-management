using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Workspaces.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Knowledge.Server.IntegrationTests;

public sealed partial class ArticleEndpointTests
{
    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task HierarchyRoutes_MoveAuditAndContextFollowTheAuthorizedWorkspace(PersistenceProvider provider)
    {
        var failAudit = new FailNextStructureAudit();
        await using var factory = new ArticleApiFactory(provider: provider, saveInterceptor: failAudit);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();
        var workspaceId = LocalWorkspaceContext.PersonalWorkspaceId;
        var path = $"/api/workspaces/{workspaceId:D}/articles";
        var otherWorkspace = await ReadJsonAsync(await client.PostAsJsonAsync("/api/workspaces", new { name = "Other" }));
        var otherWorkspaceId = otherWorkspace.RootElement.GetProperty("id").GetGuid();
        var otherPath = $"/api/workspaces/{otherWorkspaceId:D}/articles";

        var firstParent = await CreateAsync(path, "First parent");
        var nextParent = await CreateAsync(path, "Next parent");
        var moved = await CreateAsync(path, "Move me", firstParent);
        var child = await CreateAsync(path, "Child", moved);
        var foreign = await CreateAsync(otherPath, "Foreign");
        var articlePath = $"{path}/{moved:D}";
        var movePath = $"{articlePath}/parent";
        var before = await ReadJsonAsync(await client.PutAsJsonAsync(articlePath,
            new { expectedRevisionVersion = 1, title = "Edited", contentMarkdown = "# Exact\r\n" }));
        var originalRevisionId = CurrentRevision(before).GetProperty("id").GetGuid();

        var rootContext = await ReadJsonAsync(await client.GetAsync($"{path}/{firstParent:D}/context"));
        Assert.Empty(rootContext.RootElement.GetProperty("ancestors").EnumerateArray());
        Assert.False(rootContext.RootElement.GetProperty("hasMoreAncestors").GetBoolean());
        Assert.Equal(JsonValueKind.Null, rootContext.RootElement.GetProperty("article").GetProperty("parentId").ValueKind);
        Assert.Equal([firstParent, moved], await AncestorsAsync(child));

        await AssertProblemAsync(await client.GetAsync($"{path}/{foreign:D}/context"),
            HttpStatusCode.NotFound, "urn:knowledge:problem:article-not-found");
        await AssertProblemAsync(await client.GetAsync($"{otherPath}/{moved:D}/context"),
            HttpStatusCode.NotFound, "urn:knowledge:problem:article-not-found");
        await AssertProblemAsync(await client.GetAsync($"{path}/{Guid.NewGuid():D}/context"),
            HttpStatusCode.NotFound, "urn:knowledge:problem:article-not-found");
        await AssertProblemAsync(await client.PutAsJsonAsync($"{otherPath}/{moved:D}/parent",
            new { parentId = foreign, expectedStructureVersion = 1 }),
            HttpStatusCode.NotFound, "urn:knowledge:problem:article-not-found");

        foreach (var request in new object[]
        {
            new { expectedStructureVersion = 1 },
            new { parentId = moved, expectedStructureVersion = 1 },
            new { parentId = "AAAAAAAA-BBBB-3333-4444-555555555555", expectedStructureVersion = 1 },
        })
        {
            var problem = await AssertProblemAsync(await client.PutAsJsonAsync(movePath, request),
                HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
            Assert.Equal("parentId", Assert.Single(problem.RootElement.GetProperty("errors").EnumerateObject()).Name);
        }

        await AssertProblemAsync(await client.PutAsJsonAsync(movePath, new { parentId = nextParent }),
            HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
        await AssertProblemAsync(await client.PutAsJsonAsync(movePath, new { parentId = child, expectedStructureVersion = 1 }),
            HttpStatusCode.Conflict, "urn:knowledge:problem:hierarchy-conflict");
        foreach (var unavailable in new[] { foreign, Guid.NewGuid() })
        {
            var problem = await AssertProblemAsync(await client.PutAsJsonAsync(movePath,
                new { parentId = unavailable, expectedStructureVersion = 99 }),
                HttpStatusCode.NotFound, "urn:knowledge:problem:article-not-found");
            Assert.False(problem.RootElement.TryGetProperty("currentStructureVersion", out _));
        }

        failAudit.Armed = true;
        using var rejected = await client.PutAsJsonAsync(movePath, new { parentId = nextParent, expectedStructureVersion = 1 });
        Assert.Equal(HttpStatusCode.InternalServerError, rejected.StatusCode);
        using var problemBody = await ReadJsonAsync(rejected);
        Assert.Equal(["status", "title", "traceId", "type"],
            problemBody.RootElement.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal([firstParent, moved], await AncestorsAsync(child));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            Assert.Empty(await db.ArticleStructureChanges.AsNoTracking().ToListAsync());
            Assert.Equal(1, (await db.KnowledgeNodes.AsNoTracking().SingleAsync(node => node.Id == moved)).StructureVersion);
        }

        var move = await ReadJsonAsync(await client.PutAsJsonAsync(movePath, new { parentId = nextParent, expectedStructureVersion = 1 }));
        Assert.Equal(nextParent, move.RootElement.GetProperty("parentId").GetGuid());
        Assert.Equal(2, move.RootElement.GetProperty("structureVersion").GetInt32());
        Assert.Equal([nextParent, moved], await AncestorsAsync(child));
        var underDestination = await ReadJsonAsync(await client.GetAsync($"{path}?parentId={nextParent:D}"));
        Assert.Equal(moved, Assert.Single(underDestination.RootElement.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var underOriginal = await ReadJsonAsync(await client.GetAsync($"{path}?parentId={firstParent:D}"));
        Assert.Empty(underOriginal.RootElement.GetProperty("items").EnumerateArray());

        var stale = await AssertProblemAsync(await client.PutAsJsonAsync(movePath,
            new { parentId = nextParent, expectedStructureVersion = 1 }),
            HttpStatusCode.Conflict, "urn:knowledge:problem:structure-conflict");
        Assert.Equal(2, stale.RootElement.GetProperty("currentStructureVersion").GetInt32());
        var repeat = await ReadJsonAsync(await client.PutAsJsonAsync(movePath,
            new { parentId = nextParent, expectedStructureVersion = 2 }));
        Assert.Equal(2, repeat.RootElement.GetProperty("structureVersion").GetInt32());

        var toRoot = await ReadJsonAsync(await client.PutAsJsonAsync(movePath,
            new { parentId = (Guid?)null, expectedStructureVersion = 2 }));
        Assert.Equal(JsonValueKind.Null, toRoot.RootElement.GetProperty("parentId").ValueKind);
        Assert.Equal(3, toRoot.RootElement.GetProperty("structureVersion").GetInt32());
        Assert.Equal([moved], await AncestorsAsync(child));
        var after = await ReadJsonAsync(await client.GetAsync(articlePath));
        Assert.Equal(3, after.RootElement.GetProperty("structureVersion").GetInt32());
        Assert.Equal(originalRevisionId, CurrentRevision(after).GetProperty("id").GetGuid());
        Assert.Equal("# Exact\r\n", CurrentRevision(after).GetProperty("contentMarkdown").GetString());
        var childAfter = await ReadJsonAsync(await client.GetAsync($"{path}/{child:D}"));
        Assert.Equal(moved, childAfter.RootElement.GetProperty("parentId").GetGuid());
        Assert.Equal(1, childAfter.RootElement.GetProperty("structureVersion").GetInt32());

        await using var auditScope = factory.Services.CreateAsyncScope();
        var auditDb = auditScope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        var audit = await auditDb.ArticleStructureChanges.AsNoTracking().OrderBy(change => change.Version).ToListAsync();
        Assert.Collection(audit,
            change => AssertChange(change, 1, firstParent, nextParent),
            change => AssertChange(change, 2, nextParent, null));
        Assert.Equal(firstParent, (await auditDb.KnowledgeNodes.SingleAsync(node => node.Id == moved)).InitialParentId);
        Assert.Equal(2, await auditDb.KnowledgeRevisions.CountAsync(revision => revision.NodeId == moved));

        async Task<Guid> CreateAsync(string url, string title, Guid? parentId = null)
        {
            using var response = await client.PostAsJsonAsync(url, new { title, contentMarkdown = "", parentId });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var article = await ReadJsonAsync(response);
            return article.RootElement.GetProperty("id").GetGuid();
        }

        async Task<Guid[]> AncestorsAsync(Guid id)
        {
            using var response = await client.GetAsync($"{path}/{id:D}/context");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var context = await ReadJsonAsync(response);
            var subject = context.RootElement.GetProperty("article");
            Assert.Equal(id, subject.GetProperty("id").GetGuid());
            Assert.Equal(workspaceId, subject.GetProperty("workspaceId").GetGuid());
            Assert.Equal("active", subject.GetProperty("status").GetString());
            return context.RootElement.GetProperty("ancestors").EnumerateArray()
                .Select(ancestor => ancestor.GetProperty("id").GetGuid()).ToArray();
        }

        void AssertChange(ArticleStructureChange change, int previousVersion, Guid? previousParent, Guid? parent)
        {
            Assert.Equal(workspaceId, change.WorkspaceId);
            Assert.Equal(moved, change.NodeId);
            Assert.Equal(LocalWorkspaceContext.OwnerId, change.ActorId);
            Assert.Equal(TimeSpan.Zero, change.OccurredAt.Offset);
            Assert.Equal("move", change.Operation);
            Assert.Equal(previousVersion, change.PreviousVersion);
            Assert.Equal(previousVersion + 1, change.Version);
            Assert.Equal(previousParent, change.PreviousParentId);
            Assert.Equal(parent, change.ParentId);
        }
    }

    private sealed class FailNextStructureAudit : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed && eventData.Context!.ChangeTracker.Entries<ArticleStructureChange>()
                .Any(entry => entry.State == EntityState.Added))
            {
                Armed = false;
                throw new DbUpdateException("Injected structure audit insert failure.");
            }

            return ValueTask.FromResult(result);
        }
    }
}
