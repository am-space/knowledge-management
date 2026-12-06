using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Workspaces.Domain;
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
    public async Task Search_FindsCurrentContentAndReturnsExactRevisionAcrossEdits(PersistenceProvider provider)
    {
        await using var factory = new ArticleApiFactory(provider: provider);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();
        var workspaceId = LocalWorkspaceContext.PersonalWorkspaceId;
        var path = $"/api/workspaces/{workspaceId:D}/articles";
        const string markdown = "# Notes\r\n\r\nUse **cobalt** for the release.  \r\n";

        var bodyMatch = await SaveSearchArticleAsync(client, path, "Deployment", markdown);
        var titleMatch = await SaveSearchArticleAsync(client, path, "Cobalt guide", "");
        var secondTitleMatch = await SaveSearchArticleAsync(client, path, "Cobalt handbook", "");
        var archivedId = Id(await SaveSearchArticleAsync(client, path, "Archived cobalt", markdown));
        var otherWorkspace = await ReadJsonAsync(await client.PostAsJsonAsync("/api/workspaces", new { name = "Other" }));
        var otherWorkspaceId = Id(otherWorkspace.RootElement);
        var otherPath = $"/api/workspaces/{otherWorkspaceId:D}/articles";
        var foreignArticle = await SaveSearchArticleAsync(client, otherPath, "Foreign cobalt", "Only elsewhere");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            // Seed stored status directly until the archive operation is available.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "KnowledgeNodes" SET "Status" = 'Archived'
                WHERE "WorkspaceId" = {workspaceId} AND "Id" = {archivedId}
                """);
        }

        var expectedIds = new[] { Id(titleMatch), Id(secondTitleMatch) }
            .OrderBy(id => id.ToString("D"), StringComparer.Ordinal).Append(Id(bodyMatch)).ToArray();
        string? cursor = null;
        foreach (var expectedId in expectedIds)
        {
            var search = $"{path}/search?q=CoBaLt&pageSize=1";
            using var response = await client.GetAsync(cursor is null ? search : $"{search}&cursor={cursor}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var page = await ReadJsonAsync(response);
            var item = Assert.Single(page.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(expectedId, Id(item));
            Assert.Equal(workspaceId, item.GetProperty("workspaceId").GetGuid());
            Assert.Equal(["excerpt", "id", "revisionId", "revisionVersion", "title", "workspaceId"],
                item.EnumerateObject().Select(property => property.Name).Order());
            Assert.Equal(1, item.GetProperty("revisionVersion").GetInt32());
            var excerpt = item.GetProperty("excerpt").GetString();
            Assert.Contains("cobalt", excerpt, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<b>", excerpt, StringComparison.Ordinal);
            if (expectedId == Id(bodyMatch))
            {
                Assert.Equal(Id(bodyMatch.GetProperty("currentRevision")), item.GetProperty("revisionId").GetGuid());
            }

            cursor = page.RootElement.GetProperty("nextCursor").GetString();
            if (expectedId != expectedIds[^1])
            {
                Assert.False(string.IsNullOrEmpty(cursor));
                await AssertProblemAsync(await client.GetAsync($"{otherPath}/search?q=CoBaLt&pageSize=1&cursor={cursor}"),
                    HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
                await AssertProblemAsync(await client.GetAsync($"{path}/search?q=other&pageSize=1&cursor={cursor}"),
                    HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
            }
        }
        Assert.Null(cursor);

        // All words can match across title and body, with punctuation treated as a separator.
        Assert.Equal(Id(bodyMatch), Id(Assert.Single(await SearchItemsAsync(client, path, "deployment, cobalt!"))));
        Assert.Empty(await SearchItemsAsync(client, path, "deployment OR cobalt"));
        Assert.Empty(await SearchItemsAsync(client, path, "elsewhere"));
        Assert.Equal(Id(foreignArticle), Id(Assert.Single(await SearchItemsAsync(client, otherPath, "elsewhere"))));

        var revision = bodyMatch.GetProperty("currentRevision");
        var articlePath = $"{path}/{Id(bodyMatch):D}";
        using var updated = await client.PutAsJsonAsync(articlePath,
            new { expectedRevisionVersion = 1, title = "Deployment", contentMarkdown = "Now use tungsten." });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        using var current = await ReadJsonAsync(updated);
        Assert.Empty(await SearchItemsAsync(client, path, "deployment cobalt"));
        var match = Assert.Single(await SearchItemsAsync(client, path, "tungsten"));
        Assert.Equal(Id(CurrentRevision(current)), match.GetProperty("revisionId").GetGuid());
        Assert.Equal(2, match.GetProperty("revisionVersion").GetInt32());
        using var oldResponse = await client.GetAsync($"{articlePath}/revisions/{Id(revision):D}");
        Assert.Equal(HttpStatusCode.OK, oldResponse.StatusCode);
        using var old = await ReadJsonAsync(oldResponse);
        Assert.True(JsonElement.DeepEquals(revision, old.RootElement));

        foreach (var url in new[]
        {
            $"{articlePath}/revisions/{Id(titleMatch.GetProperty("currentRevision")):D}",
            $"{path}/{Id(foreignArticle):D}/revisions/{Id(foreignArticle.GetProperty("currentRevision")):D}",
        })
        {
            await AssertProblemAsync(await client.GetAsync(url),
                HttpStatusCode.NotFound, "urn:knowledge:problem:revision-not-found");
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            var membership = await db.Memberships.SingleAsync(item => item.WorkspaceId == otherWorkspaceId);
            db.Entry(membership).Property(item => item.Role).CurrentValue = MembershipRole.Viewer;
            await db.SaveChangesAsync();
        }
        await AssertProblemAsync(await client.GetAsync($"{otherPath}/search?q=elsewhere"),
            HttpStatusCode.NotFound, "urn:knowledge:problem:workspace-not-found");
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task Search_FindsAWordWithCombiningMarksCopiedFromMarkdown(PersistenceProvider provider)
    {
        await using var factory = new ArticleApiFactory(provider: provider);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();
        var path = $"/api/workspaces/{LocalWorkspaceContext.PersonalWorkspaceId:D}/articles";
        const string copiedWord = "re\u0301sume\u0301";
        var article = await SaveSearchArticleAsync(client, path, "Application", $"Attach your **{copiedWord}**.");

        var hit = Assert.Single(await SearchItemsAsync(client, path, copiedWord));
        Assert.Equal(Id(article), Id(hit));
        Assert.Equal(Id(article.GetProperty("currentRevision")), hit.GetProperty("revisionId").GetGuid());
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task Search_BoundsTitleExcerptAndPreservesFullTitle(PersistenceProvider provider)
    {
        await using var factory = new ArticleApiFactory(provider: provider);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();
        var path = $"/api/workspaces/{LocalWorkspaceContext.PersonalWorkspaceId:D}/articles";
        var title = "Cobalt " + new string('x', 393);
        var article = await SaveSearchArticleAsync(client, path, title, "");

        var hit = Assert.Single(await SearchItemsAsync(client, path, "cobalt"));
        Assert.Equal(Id(article), Id(hit));
        Assert.Equal(title, hit.GetProperty("title").GetString());
        Assert.Equal(title[..320], hit.GetProperty("excerpt").GetString());
    }

    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Search_PostgreSqlKeepsDocumentsThatExceedNativeVectorSizeSearchable()
    {
        await using var factory = new ArticleApiFactory(provider: PersistenceProvider.PostgreSql);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();
        var path = $"/api/workspaces/{LocalWorkspaceContext.PersonalWorkspaceId:D}/articles";
        var markdown = string.Join(' ', Enumerable.Range(1, 200_000).Select(number => $"term{number}")) + " lasttoken";
        var article = await SaveSearchArticleAsync(client, path, "Handbook", markdown);

        var hit = Assert.Single(await SearchItemsAsync(client, path, "handbook lasttoken"));
        Assert.Equal(Id(article), Id(hit));
        Assert.Equal(Id(article.GetProperty("currentRevision")), hit.GetProperty("revisionId").GetGuid());
        Assert.Contains("lasttoken", hit.GetProperty("excerpt").GetString(), StringComparison.Ordinal);

        using var updated = await client.PutAsJsonAsync($"{path}/{Id(article):D}",
            new { expectedRevisionVersion = 1, title = "Handbook", contentMarkdown = "New body." });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Empty(await SearchItemsAsync(client, path, "lasttoken"));
    }

    [Fact]
    public async Task Search_RejectsInvalidInputsAndReturnsAnEmptyPage()
    {
        await using var factory = new ArticleApiFactory();
        using var client = factory.CreateClient();
        var path = $"/api/workspaces/{LocalWorkspaceContext.PersonalWorkspaceId:D}/articles/search";
        foreach (var (query, field) in new[]
        {
            ("", "q"),
            ("?q=", "q"),
            ("?q=***", "q"),
            ($"?q={Uri.EscapeDataString("\u0301")}", "q"),
            ($"?q={new string('a', 201)}", "q"),
            ("?q=first&q=second", "q"),
            ("?q=first&pageSize=101", "pageSize"),
            ("?q=first&pageSize=1&pageSize=2", "pageSize"),
            ("?q=first&cursor=invalid", "cursor"),
        })
        {
            var problem = await AssertProblemAsync(await client.GetAsync(path + query),
                HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
            Assert.Equal(field, Assert.Single(problem.RootElement.GetProperty("errors").EnumerateObject()).Name);
        }

        using var response = await client.GetAsync($"{path}?q=unmatched");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"items":[],"nextCursor":null}""", await response.Content.ReadAsStringAsync());
    }

    private static async Task<JsonElement> SaveSearchArticleAsync(
        HttpClient client, string path, string title, string contentMarkdown)
    {
        using var response = await client.PostAsJsonAsync(path, new { title, contentMarkdown });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var article = await ReadJsonAsync(response);
        return article.RootElement.Clone();
    }

    private static async Task<JsonElement[]> SearchItemsAsync(HttpClient client, string path, string query)
    {
        using var response = await client.GetAsync($"{path}/search?q={Uri.EscapeDataString(query)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var page = await ReadJsonAsync(response);
        return page.RootElement.GetProperty("items").EnumerateArray().Select(item => item.Clone()).ToArray();
    }

    private static Guid Id(JsonElement element) => element.GetProperty("id").GetGuid();
}
