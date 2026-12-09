using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Workspaces.Infrastructure;

namespace Knowledge.Server.IntegrationTests;

public sealed partial class ArticleEndpointTests
{
    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task RelationRoutes_ValidateScopeAndReturnDirectionsWithBoundedPages(PersistenceProvider provider)
    {
        await using var factory = new ArticleApiFactory(provider: provider);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();

        var workspaceId = LocalWorkspaceContext.PersonalWorkspaceId;
        var workspace = $"/api/workspaces/{workspaceId:D}";
        using var other = await ReadJsonAsync(await client.PostAsJsonAsync("/api/workspaces", new { name = "Other" }));
        var otherWorkspace = $"/api/workspaces/{Id(other.RootElement):D}";
        const string privateMarkdown = "Markdown content stays on the Article read route.";
        var a = await CreateArticleAsync(workspace, "Article A");
        var b = await CreateArticleAsync(workspace, "Article B");
        var foreign = await CreateArticleAsync(otherWorkspace, "Foreign Article");
        var atA = $"{workspace}/articles/{a:D}/relations";
        var atB = $"{workspace}/articles/{b:D}/relations";

        using var empty = await ReadJsonAsync(await client.GetAsync(atA));
        Assert.Empty(empty.RootElement.GetProperty("items").EnumerateArray());
        AssertNeighbors(empty.RootElement);
        Assert.Equal(JsonValueKind.Null, empty.RootElement.GetProperty("nextCursor").ValueKind);

        var related = await CreateRelationAsync(atB, a, "relates_to", "undirected");
        var dependency = await CreateRelationAsync(atA, b, "depends_on", "outgoing");
        var replacement = await CreateRelationAsync(atA, b, "supersedes", "outgoing");
        Assert.Equal(a.CompareTo(b) < 0 ? a : b, related.Source);
        Assert.Equal(a.CompareTo(b) < 0 ? b : a, related.Target);
        Assert.Equal(a, dependency.Source);
        Assert.Equal(b, dependency.Target);

        using (var renamed = await client.PutAsJsonAsync($"{workspace}/articles/{b:D}",
            new { title = "Renamed B", contentMarkdown = privateMarkdown, expectedRevisionVersion = 1 }))
        {
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        }

        using var duplicates = await AssertProblemAsync(await PostAsync(atA, b, "relates_to"),
            HttpStatusCode.Conflict, "urn:knowledge:problem:relation-conflict");
        Assert.Equal("duplicate", duplicates.RootElement.GetProperty("reason").GetString());
        using var cycle = await AssertProblemAsync(await PostAsync(atB, a, "depends_on"),
            HttpStatusCode.Conflict, "urn:knowledge:problem:relation-conflict");
        Assert.Equal("cycle", cycle.RootElement.GetProperty("reason").GetString());

        using var outgoing = await ReadJsonAsync(await client.GetAsync(atA));
        using var incoming = await ReadJsonAsync(await client.GetAsync(atB));
        AssertNeighbors(outgoing.RootElement, (b, "Renamed B"));
        AssertNeighbors(incoming.RootElement, (a, "Article A"));
        Assert.DoesNotContain(privateMarkdown, outgoing.RootElement.GetRawText(), StringComparison.Ordinal);
        foreach (var (list, directed) in new[] { (outgoing, "outgoing"), (incoming, "incoming") })
        {
            var edges = list.RootElement.GetProperty("items").EnumerateArray()
                .ToDictionary(Id, item => item.GetProperty("direction").GetString());
            Assert.Equal(3, edges.Count);
            Assert.Equal("undirected", edges[related.Id]);
            Assert.Equal(directed, edges[dependency.Id]);
            Assert.Equal(directed, edges[replacement.Id]);
        }

        using var firstPage = await ReadJsonAsync(await client.GetAsync($"{atA}?pageSize=2"));
        Assert.Equal(2, firstPage.RootElement.GetProperty("items").GetArrayLength());
        AssertNeighbors(firstPage.RootElement, (b, "Renamed B"));
        var cursor = firstPage.RootElement.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));
        using var lastPage = await ReadJsonAsync(await client.GetAsync($"{atA}?pageSize=2&cursor={cursor}"));
        var last = Assert.Single(lastPage.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(Id(outgoing.RootElement.GetProperty("items")[2]), Id(last));
        AssertNeighbors(lastPage.RootElement, (b, "Renamed B"));
        Assert.Equal(JsonValueKind.Null, lastPage.RootElement.GetProperty("nextCursor").ValueKind);

        foreach (var response in new[]
        {
            await client.GetAsync($"{atA}?pageSize=101"),
            await client.GetAsync($"{atA}?pageSize=1&pageSize=2"),
            await client.GetAsync($"{atA}?pageSize=1&cursor={cursor}"),
            await client.GetAsync($"{atB}?pageSize=2&cursor={cursor}"),
            await client.GetAsync($"{otherWorkspace}/articles/{foreign:D}/relations?pageSize=2&cursor={cursor}"),
            await client.GetAsync($"{workspace}/articles?pageSize=2&cursor={cursor}"),
            await client.DeleteAsync($"{workspace}/relations/invalid"),
            await client.PostAsJsonAsync(atA, new { targetId = "invalid", type = "relates_to" }),
            await PostAsync(atA, a, "relates_to"),
            await PostAsync(atA, b, "Depends_On"),
        })
        {
            using var invalid = await AssertProblemAsync(response, HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
        }

        foreach (var response in new[]
        {
            await PostAsync(atA, foreign, "relates_to"),
            await PostAsync(atA, Guid.NewGuid(), "relates_to"),
            await client.GetAsync($"{workspace}/articles/{foreign:D}/relations"),
            await client.GetAsync($"{workspace}/articles/{Guid.NewGuid():D}/relations"),
        })
        {
            using var missing = await AssertProblemAsync(response, HttpStatusCode.NotFound, "urn:knowledge:problem:article-not-found");
        }

        foreach (var path in new[] { $"{otherWorkspace}/relations/{related.Id:D}", $"{workspace}/relations/{Guid.NewGuid():D}" })
        {
            using var missing = await AssertProblemAsync(await client.DeleteAsync(path),
                HttpStatusCode.NotFound, "urn:knowledge:problem:relation-not-found");
        }

        using (var archived = await client.PutAsJsonAsync($"{workspace}/articles/{b:D}/status",
            new { status = "archived", expectedStructureVersion = 1 }))
        {
            Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        }
        using var hidden = await AssertProblemAsync(await client.GetAsync(atB), HttpStatusCode.NotFound,
            "urn:knowledge:problem:article-not-found");
        using var hiddenLinks = await ReadJsonAsync(await client.GetAsync(atA));
        Assert.Empty(hiddenLinks.RootElement.GetProperty("items").EnumerateArray());
        AssertNeighbors(hiddenLinks.RootElement);
        using var createBlocked = await AssertProblemAsync(await PostAsync(atA, b, "supersedes"), HttpStatusCode.Conflict,
            "urn:knowledge:problem:article-archived");
        using var removeBlocked = await AssertProblemAsync(await client.DeleteAsync($"{workspace}/relations/{related.Id:D}"),
            HttpStatusCode.Conflict, "urn:knowledge:problem:article-archived");
        using (var restored = await client.PutAsJsonAsync($"{workspace}/articles/{b:D}/status",
            new { status = "active", expectedStructureVersion = 2 }))
        {
            Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var removed = await client.DeleteAsync($"{workspace}/relations/{related.Id:D}");
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        }
        using var afterRemove = await ReadJsonAsync(await client.GetAsync(atA));
        Assert.Equal(2, afterRemove.RootElement.GetProperty("items").GetArrayLength());
        Assert.DoesNotContain(afterRemove.RootElement.GetProperty("items").EnumerateArray(), item => Id(item) == related.Id);

        static void AssertNeighbors(JsonElement page, params (Guid Id, string Title)[] expected)
        {
            var neighbors = page.GetProperty("relatedArticles").EnumerateArray().Select(item =>
            {
                Assert.Equal(["id", "title"], item.EnumerateObject().Select(property => property.Name).Order());
                return (Id(item), item.GetProperty("title").GetString()!);
            });
            Assert.Equal(expected, neighbors);
        }

        async Task<Guid> CreateArticleAsync(string path, string title)
        {
            using var response = await client.PostAsJsonAsync($"{path}/articles", new { title, contentMarkdown = privateMarkdown });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var body = await ReadJsonAsync(response);
            return Id(body.RootElement);
        }

        Task<HttpResponseMessage> PostAsync(string path, Guid targetId, string type) =>
            client.PostAsJsonAsync(path, new { targetId, type });

        async Task<(Guid Id, Guid Source, Guid Target)> CreateRelationAsync(
            string path, Guid targetId, string type, string direction)
        {
            using var response = await PostAsync(path, targetId, type);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var body = await ReadJsonAsync(response);
            var item = body.RootElement;
            var id = Id(item);
            Assert.Equal($"{workspace}/relations/{id:D}", response.Headers.Location?.OriginalString);
            Assert.Equal(workspaceId, item.GetProperty("workspaceId").GetGuid());
            Assert.Equal(type, item.GetProperty("type").GetString());
            Assert.Equal(direction, item.GetProperty("direction").GetString());
            Assert.Equal(TimeSpan.Zero, item.GetProperty("createdAt").GetDateTimeOffset().Offset);
            Assert.Equal(LocalWorkspaceContext.OwnerId, item.GetProperty("createdBy").GetGuid());
            return (id, item.GetProperty("sourceId").GetGuid(), item.GetProperty("targetId").GetGuid());
        }
    }
}
