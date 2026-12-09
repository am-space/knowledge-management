using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Workspaces.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Knowledge.Server.IntegrationTests;

public sealed partial class ArticleEndpointTests
{
    [Theory]
    [InlineData(PersistenceProvider.Sqlite, true)]
    [InlineData(PersistenceProvider.Sqlite, false)]
    [InlineData(PersistenceProvider.PostgreSql, true)]
    [InlineData(PersistenceProvider.PostgreSql, false)]
    [Trait("Category", "PostgreSql")]
    public async Task WorkspaceExport_RejectsInvalidArticleRevisionHistory(PersistenceProvider provider, bool hasGap)
    {
        await using var factory = new ArticleApiFactory(provider: provider);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();

        var workspaceId = LocalWorkspaceContext.PersonalWorkspaceId;
        var path = $"/api/workspaces/{workspaceId:D}";
        var created = await CreateHistoryArticleAsync(client, $"{path}/articles", "Original", "Private Markdown");
        var articleId = Id(created);
        var firstRevisionId = Id(created.GetProperty("currentRevision"));
        using var edit = await client.PutAsJsonAsync($"{path}/articles/{articleId:D}", new
        {
            expectedRevisionVersion = 1,
            title = "Edited",
            contentMarkdown = "Second revision",
        });
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        using var edited = await ReadJsonAsync(edit);
        var secondRevisionId = Id(CurrentRevision(edited));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            if (hasGap)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "KnowledgeRevisions" SET "Version" = 3
                    WHERE "WorkspaceId" = {workspaceId} AND "Id" = {secondRevisionId}
                    """);
            }
            else
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "KnowledgeNodes" SET "CurrentRevisionId" = {firstRevisionId}
                    WHERE "WorkspaceId" = {workspaceId} AND "Id" = {articleId}
                    """);
            }
        }

        using var response = await client.GetAsync($"{path}/export");
        using var problem = await AssertProblemAsync(response, HttpStatusCode.Conflict,
            "urn:knowledge:problem:workspace-export-incomplete");
        Assert.Null(response.Content.Headers.ContentDisposition);
        Assert.Equal(articleId, problem.RootElement.GetProperty("articleId").GetGuid());
        Assert.Equal("An Article's revisions must start at version 1, advance by one, and end at its current revision.",
            problem.RootElement.GetProperty("detail").GetString());
        Assert.DoesNotContain("Private Markdown", problem.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task RevisionRoutes_PageExactHistoryAndRestoreAsANewCurrentRevision(PersistenceProvider provider)
    {
        await using var factory = new ArticleApiFactory(provider: provider);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();

        var articles = $"/api/workspaces/{LocalWorkspaceContext.PersonalWorkspaceId:D}/articles";
        const string markdown = "# Cobalt\r\n\r\n- café\t  \n\n";
        var created = await CreateHistoryArticleAsync(client, articles, "Original", markdown);
        var article = $"{articles}/{Id(created):D}";
        var history = $"{article}/revisions";
        var original = created.GetProperty("currentRevision");

        using var update = await client.PutAsJsonAsync(article,
            new { expectedRevisionVersion = 1, title = "Intervening", contentMarkdown = "Now tungsten." });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        using var edited = await ReadJsonAsync(update);
        var intervening = CurrentRevision(edited);

        using var firstResponse = await client.GetAsync($"{history}?pageSize=1");
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        using var first = await ReadJsonAsync(firstResponse);
        Assert.True(JsonElement.DeepEquals(intervening, Assert.Single(first.RootElement.GetProperty("items").EnumerateArray())));
        var cursor = first.RootElement.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));

        var exact = $"{history}/{Id(original):D}";
        using var exactResponse = await client.GetAsync(exact);
        Assert.Equal(HttpStatusCode.OK, exactResponse.StatusCode);
        using var historical = await ReadJsonAsync(exactResponse);
        Assert.True(JsonElement.DeepEquals(original, historical.RootElement));
        Assert.Equal(markdown, historical.RootElement.GetProperty("contentMarkdown").GetString());

        var restorePath = $"{exact}/restore";
        using var staleResponse = await client.PostAsJsonAsync(restorePath, new { expectedRevisionVersion = 1 });
        using var stale = await AssertProblemAsync(staleResponse, HttpStatusCode.Conflict,
            "urn:knowledge:problem:revision-conflict");
        Assert.Equal(2, stale.RootElement.GetProperty("currentRevisionVersion").GetInt32());
        using var unchanged = await ReadJsonAsync(await client.GetAsync(article));
        Assert.True(JsonElement.DeepEquals(intervening, CurrentRevision(unchanged)));

        using var restoredResponse = await client.PostAsJsonAsync(restorePath, new { expectedRevisionVersion = 2 });
        Assert.Equal(HttpStatusCode.OK, restoredResponse.StatusCode);
        using var restored = await ReadJsonAsync(restoredResponse);
        var revision = CurrentRevision(restored);
        Assert.Equal(Id(created), Id(restored.RootElement));
        Assert.Equal(1, restored.RootElement.GetProperty("structureVersion").GetInt32());
        Assert.Equal(3, revision.GetProperty("version").GetInt32());
        Assert.NotEqual(Id(original), Id(revision));
        Assert.NotEqual(Id(intervening), Id(revision));
        Assert.Equal("Original", revision.GetProperty("title").GetString());
        Assert.Equal(markdown, revision.GetProperty("contentMarkdown").GetString());
        Assert.Equal(LocalWorkspaceContext.OwnerId, revision.GetProperty("createdBy").GetGuid());
        AssertUtcTimestamp(revision.GetProperty("createdAt").GetString());

        using var nextResponse = await client.GetAsync($"{history}?pageSize=1&cursor={cursor}");
        Assert.Equal(HttpStatusCode.OK, nextResponse.StatusCode);
        using var next = await ReadJsonAsync(nextResponse);
        Assert.True(JsonElement.DeepEquals(original, Assert.Single(next.RootElement.GetProperty("items").EnumerateArray())));
        Assert.Equal(JsonValueKind.Null, next.RootElement.GetProperty("nextCursor").ValueKind);

        using var allResponse = await client.GetAsync(history);
        Assert.Equal(HttpStatusCode.OK, allResponse.StatusCode);
        using var all = await ReadJsonAsync(allResponse);
        var items = all.RootElement.GetProperty("items");
        Assert.Equal(3, items.GetArrayLength());
        Assert.True(JsonElement.DeepEquals(revision, items[0]));
        Assert.True(JsonElement.DeepEquals(intervening, items[1]));
        Assert.True(JsonElement.DeepEquals(original, items[2]));
        Assert.Equal(JsonValueKind.Null, all.RootElement.GetProperty("nextCursor").ValueKind);
        Assert.Equal(Id(revision), Assert.Single(await SearchItemsAsync(client, articles, "cobalt"))
            .GetProperty("revisionId").GetGuid());
        Assert.Empty(await SearchItemsAsync(client, articles, "tungsten"));
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task RevisionRoutes_RejectInvalidUnavailableAndForeignTargets(PersistenceProvider provider)
    {
        await using var factory = new ArticleApiFactory(provider: provider);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();

        var articles = $"/api/workspaces/{LocalWorkspaceContext.PersonalWorkspaceId:D}/articles";
        using var other = await ReadJsonAsync(await client.PostAsJsonAsync("/api/workspaces", new { name = "Other" }));
        var otherArticles = $"/api/workspaces/{Id(other.RootElement):D}/articles";
        var parent = await CreateHistoryArticleAsync(client, articles, "Parent", "");
        var child = await CreateHistoryArticleAsync(client, articles, "Child", "Initial", Id(parent));
        var foreign = await CreateHistoryArticleAsync(client, otherArticles, "Foreign", "Private");
        var article = $"{articles}/{Id(child):D}";
        var history = $"{article}/revisions";
        var originalId = Id(child.GetProperty("currentRevision"));
        var foreignId = Id(foreign.GetProperty("currentRevision"));
        var restorePath = $"{history}/{originalId:D}/restore";
        using var edit = await client.PutAsJsonAsync(article,
            new { expectedRevisionVersion = 1, title = "Child edited", contentMarkdown = "Edited" });
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        using var first = await ReadJsonAsync(await client.GetAsync($"{history}?pageSize=1"));
        var cursor = first.RootElement.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));

        foreach (var (response, field) in new[]
        {
            (await client.GetAsync($"{history}?pageSize=101"), "pageSize"),
            (await client.GetAsync($"{history}?pageSize=1&pageSize=2"), "pageSize"),
            (await client.GetAsync($"{history}?cursor="), "cursor"),
            (await client.GetAsync($"{history}?cursor=a&cursor=b"), "cursor"),
            (await client.GetAsync($"{history}?pageSize=2&cursor={cursor}"), "cursor"),
            (await client.GetAsync($"{articles}/{Id(parent):D}/revisions?pageSize=1&cursor={cursor}"), "cursor"),
            (await client.GetAsync($"{otherArticles}/{Id(child):D}/revisions?pageSize=1&cursor={cursor}"), "cursor"),
            (await client.GetAsync($"{articles}/invalid/revisions"), "id"),
            (await client.PostAsJsonAsync($"{history}/invalid/restore", new { expectedRevisionVersion = 2 }), "revisionId"),
            (await client.PostAsJsonAsync(restorePath, new { }), "expectedRevisionVersion"),
            (await client.PostAsJsonAsync(restorePath, new { expectedRevisionVersion = -1 }), "expectedRevisionVersion"),
        })
        {
            using var invalidResponse = response;
            using var invalid = await AssertProblemAsync(response, HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
            Assert.Equal(field, Assert.Single(invalid.RootElement.GetProperty("errors").EnumerateObject()).Name);
        }

        foreach (var id in new[] { Guid.NewGuid(), Id(parent.GetProperty("currentRevision")), foreignId })
        {
            using var missingRead = await client.GetAsync($"{history}/{id:D}");
            using var readProblem = await AssertProblemAsync(missingRead, HttpStatusCode.NotFound,
                "urn:knowledge:problem:revision-not-found");
            using var missingRestore = await client.PostAsJsonAsync($"{history}/{id:D}/restore", new { expectedRevisionVersion = 1 });
            using var restoreProblem = await AssertProblemAsync(missingRestore, HttpStatusCode.NotFound,
                "urn:knowledge:problem:revision-not-found");
        }

        var foreignHistory = $"{articles}/{Id(foreign):D}/revisions";
        using var unauthorized = await client.GetAsync($"/api/workspaces/{Guid.NewGuid():D}/articles/{Id(child):D}/revisions");
        using var unavailableWorkspace = await AssertProblemAsync(unauthorized, HttpStatusCode.NotFound,
            "urn:knowledge:problem:workspace-not-found");
        using var archived = await client.PutAsJsonAsync($"{articles}/{Id(parent):D}/status",
            new { status = "archived", expectedStructureVersion = 1 });
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);

        foreach (var response in new[]
        {
            await client.GetAsync(foreignHistory),
            await client.PostAsJsonAsync($"{foreignHistory}/{foreignId:D}/restore", new { expectedRevisionVersion = 1 }),
            await client.GetAsync($"{history}?pageSize=1&cursor={cursor}"),
            await client.PostAsJsonAsync(restorePath, new { expectedRevisionVersion = 2 }),
        })
        {
            using var hiddenResponse = response;
            using var hidden = await AssertProblemAsync(response, HttpStatusCode.NotFound, "urn:knowledge:problem:article-not-found");
        }

        using var unarchived = await client.PutAsJsonAsync($"{articles}/{Id(parent):D}/status",
            new { status = "active", expectedStructureVersion = 2 });
        Assert.Equal(HttpStatusCode.OK, unarchived.StatusCode);
        using var unchanged = await ReadJsonAsync(await client.GetAsync(history));
        var revisions = unchanged.RootElement.GetProperty("items");
        Assert.Equal(2, revisions.GetArrayLength());
        using var updated = await ReadJsonAsync(edit);
        Assert.True(JsonElement.DeepEquals(CurrentRevision(updated), revisions[0]));
        Assert.Equal(originalId, Id(revisions[1]));
    }

    private static async Task<JsonElement> CreateHistoryArticleAsync(
        HttpClient client, string path, string title, string contentMarkdown, Guid? parentId = null)
    {
        using var response = await client.PostAsJsonAsync(path, new { title, contentMarkdown, parentId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var article = await ReadJsonAsync(response);
        return article.RootElement.Clone();
    }
}
