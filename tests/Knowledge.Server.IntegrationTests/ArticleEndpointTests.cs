using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Workspaces.Features;
using Knowledge.Server.Workspaces.Domain;
using Knowledge.Server.Workspaces.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Knowledge.Server.IntegrationTests;

public sealed partial class ArticleEndpointTests
{
    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task ScopedRoutes_DiscoverLegacyRootsAndPreserveNestedArticles(PersistenceProvider provider)
    {
        await using var factory = new ArticleApiFactory(provider: provider);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();
        var workspaceId = LocalWorkspaceContext.PersonalWorkspaceId;
        var path = $"/api/workspaces/{workspaceId:D}/articles";
        var empty = await ReadJsonAsync(await client.GetAsync(path));
        Assert.Equal("""{"items":[],"nextCursor":null}""", empty.RootElement.GetRawText());

        var legacyCreate = await client.PostAsJsonAsync("/api/articles", new { title = "Legacy", contentMarkdown = "Original" });
        Assert.Equal(HttpStatusCode.Created, legacyCreate.StatusCode);
        var legacy = await ReadJsonAsync(legacyCreate);
        var parentId = legacy.RootElement.GetProperty("id").GetGuid();

        var rootCreate = await client.PostAsJsonAsync(path, new { title = "Root", contentMarkdown = "", parentId = (Guid?)null });
        Assert.Equal(HttpStatusCode.Created, rootCreate.StatusCode);
        var root = await ReadJsonAsync(rootCreate);
        Assert.Equal(JsonValueKind.Null, root.RootElement.GetProperty("parentId").ValueKind);
        var childCreate = await client.PostAsJsonAsync(path, new { title = " Child ", contentMarkdown = "# Exact\r\n", parentId });
        Assert.Equal(HttpStatusCode.Created, childCreate.StatusCode);
        var child = await ReadJsonAsync(childCreate);
        var childId = child.RootElement.GetProperty("id").GetGuid();
        var childPath = $"{path}/{childId:D}";
        Assert.Equal(childPath, childCreate.Headers.Location?.OriginalString);
        Assert.Equal(["createdAt", "createdBy", "currentRevision", "id", "parentId", "status", "structureVersion",
                      "type", "workspaceId"],
            child.RootElement.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(workspaceId, child.RootElement.GetProperty("workspaceId").GetGuid());
        Assert.Equal(parentId, child.RootElement.GetProperty("parentId").GetGuid());
        Assert.Equal("article", child.RootElement.GetProperty("type").GetString());
        Assert.Equal(LocalWorkspaceContext.OwnerId, child.RootElement.GetProperty("createdBy").GetGuid());
        AssertUtcTimestamp(child.RootElement.GetProperty("createdAt").GetString());
        Assert.Equal(["contentMarkdown", "createdAt", "createdBy", "id", "title", "version"],
            CurrentRevision(child).EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal("Child", CurrentRevision(child).GetProperty("title").GetString());
        Assert.Equal("# Exact\r\n", CurrentRevision(child).GetProperty("contentMarkdown").GetString());
        Assert.Equal(1, CurrentRevision(child).GetProperty("version").GetInt32());
        var getChild = await client.GetAsync(childPath);
        Assert.Equal(HttpStatusCode.OK, getChild.StatusCode);
        Assert.True(JsonElement.DeepEquals(child.RootElement, (await ReadJsonAsync(getChild)).RootElement));

        var firstResponse = await client.GetAsync($"{path}?pageSize=1");
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        var first = await ReadJsonAsync(firstResponse);
        Assert.Equal(["items", "nextCursor"], first.RootElement.EnumerateObject().Select(property => property.Name).Order());
        var summary = Assert.Single(first.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(["createdAt", "currentRevisionId", "currentRevisionVersion", "hasChildren", "id",
                      "parentId", "title", "type", "workspaceId"],
            summary.EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(parentId, summary.GetProperty("id").GetGuid());
        Assert.Equal(workspaceId, summary.GetProperty("workspaceId").GetGuid());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("parentId").ValueKind);
        Assert.True(summary.GetProperty("hasChildren").GetBoolean());
        Assert.Equal(CurrentRevision(legacy).GetProperty("id").GetGuid(), summary.GetProperty("currentRevisionId").GetGuid());
        Assert.Equal(1, summary.GetProperty("currentRevisionVersion").GetInt32());
        var cursor = first.RootElement.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));
        var second = await ReadJsonAsync(await client.GetAsync($"{path}?pageSize=1&cursor={cursor}"));
        Assert.Equal(root.RootElement.GetProperty("id").GetGuid(),
            Assert.Single(second.RootElement.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, second.RootElement.GetProperty("nextCursor").ValueKind);
        var children = await ReadJsonAsync(await client.GetAsync($"{path}?parentId={parentId:D}"));
        Assert.Equal(childId, Assert.Single(children.RootElement.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var leaves = await ReadJsonAsync(await client.GetAsync($"{path}?parentId={childId:D}"));
        Assert.Equal("""{"items":[],"nextCursor":null}""", leaves.RootElement.GetRawText());

        foreach (var attemptedParent in new Guid?[] { null, parentId, childId })
        {
            var problem = await AssertProblemAsync(await client.PutAsJsonAsync(childPath,
                new { expectedRevisionVersion = 1, title = "Rejected", contentMarkdown = "", parentId = attemptedParent }),
                HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
            Assert.Equal("parentId", Assert.Single(problem.RootElement.GetProperty("errors").EnumerateObject()).Name);
        }

        var legacyUpdate = await client.PutAsJsonAsync($"/api/articles/{childId:D}",
            new { expectedRevisionVersion = 1, title = "Legacy edit", contentMarkdown = "New", parentId = (Guid?)null });
        Assert.Equal(HttpStatusCode.OK, legacyUpdate.StatusCode);
        Assert.False((await ReadJsonAsync(legacyUpdate)).RootElement.TryGetProperty("parentId", out _));
        var stale = await AssertProblemAsync(await client.PutAsJsonAsync(childPath,
            new { expectedRevisionVersion = 1, title = "Stale", contentMarkdown = "" }),
            HttpStatusCode.Conflict, "urn:knowledge:problem:revision-conflict");
        Assert.Equal(2, stale.RootElement.GetProperty("currentRevisionVersion").GetInt32());
        var editedResponse = await client.PutAsJsonAsync(childPath,
            new { expectedRevisionVersion = 2, title = "Scoped edit", contentMarkdown = "Current" });
        Assert.Equal(HttpStatusCode.OK, editedResponse.StatusCode);
        var edited = await ReadJsonAsync(editedResponse);
        Assert.Equal(parentId, edited.RootElement.GetProperty("parentId").GetGuid());
        Assert.Equal(3, CurrentRevision(edited).GetProperty("version").GetInt32());
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task ScopedRoutes_AuthorizeEveryOperationAndValidateParentAndCursor(PersistenceProvider provider)
    {
        await using var factory = new ArticleApiFactory(provider: provider);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();
        var defaultId = LocalWorkspaceContext.PersonalWorkspaceId;
        var defaultPath = $"/api/workspaces/{defaultId:D}/articles";
        var owned = await ReadJsonAsync(await client.PostAsJsonAsync("/api/workspaces", new { name = "Other owned" }));
        var ownedId = owned.RootElement.GetProperty("id").GetGuid();
        var ownedPath = $"/api/workspaces/{ownedId:D}/articles";
        var article = await ReadJsonAsync(await client.PostAsJsonAsync(ownedPath, new { title = "Private", contentMarkdown = "" }));
        var articleId = article.RootElement.GetProperty("id").GetGuid();
        var secondCreate = await client.PostAsJsonAsync(ownedPath, new { title = "Second", contentMarkdown = "" });
        Assert.Equal(HttpStatusCode.Created, secondCreate.StatusCode);
        var first = await ReadJsonAsync(await client.GetAsync($"{ownedPath}?pageSize=1"));
        var cursor = first.RootElement.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));
        var update = new { expectedRevisionVersion = 1, title = "Attempt", contentMarkdown = "" };
        var create = new { title = "Rejected", contentMarkdown = "", parentId = articleId };

        foreach (var response in new[]
        {
            await client.GetAsync($"{defaultPath}?parentId={articleId:D}"),
            await client.PostAsJsonAsync(defaultPath, create),
            await client.GetAsync($"{defaultPath}/{articleId:D}"),
            await client.PutAsJsonAsync($"{defaultPath}/{articleId:D}", update),
        })
        {
            await AssertProblemAsync(response, HttpStatusCode.NotFound, "urn:knowledge:problem:article-not-found");
        }

        foreach (var (url, field) in new[]
        {
            ("/api/workspaces/invalid/articles", "workspaceId"),
            ($"{defaultPath}/invalid", "id"),
            ($"{defaultPath}?parentId=", "parentId"),
            ($"{defaultPath}?parentId=null", "parentId"),
            ($"{defaultPath}?parentId={articleId:D}&parentId={articleId:D}", "parentId"),
            ($"{defaultPath}?pageSize=1&pageSize=2", "pageSize"),
            ($"{defaultPath}?pageSize=0", "pageSize"),
            ($"{defaultPath}?pageSize=1&cursor={cursor}", "cursor"),
            ($"{ownedPath}?pageSize=1&cursor={cursor}&parentId={articleId:D}", "cursor"),
            ($"{ownedPath}?cursor=x&cursor=y", "cursor"),
        })
        {
            var problem = await AssertProblemAsync(await client.GetAsync(url),
                HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
            Assert.Equal(field, Assert.Single(problem.RootElement.GetProperty("errors").EnumerateObject()).Name);
        }
        foreach (var invalidParent in new object[] { 123, "null", "AAAAAAAA-BBBB-3333-4444-555555555555" })
        {
            var problem = await AssertProblemAsync(await client.PostAsJsonAsync(defaultPath,
                new { title = "No", contentMarkdown = "", parentId = invalidParent }),
                HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
            Assert.Equal("parentId", Assert.Single(problem.RootElement.GetProperty("errors").EnumerateObject()).Name);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            var membership = await db.Memberships.SingleAsync(m => m.WorkspaceId == ownedId);
            db.Entry(membership).Property(item => item.Role).CurrentValue = MembershipRole.Viewer;
            var otherActor = new User(Guid.NewGuid(), "New owner", DateTimeOffset.UtcNow);
            db.Users.Add(otherActor);
            db.Memberships.Add(new Membership(ownedId, otherActor.Id, MembershipRole.Owner, DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }

        foreach (var workspace in new[] { $"/api/workspaces/{ownedId:D}", $"/api/workspaces/{Guid.NewGuid():D}" })
        {
            var path = $"{workspace}/articles";
            foreach (var response in new[]
            {
                await client.GetAsync($"{path}?pageSize=1&cursor={cursor}"),
                await client.GetAsync($"{path}?parentId={articleId:D}"),
                await client.GetAsync($"{path}/{articleId:D}"),
                await client.GetAsync($"{path}/{articleId:D}/context"),
                await client.GetAsync($"{path}/{articleId:D}/recovery"),
                await client.GetAsync($"{path}/{articleId:D}/relations"),
                await client.PostAsJsonAsync($"{path}/{articleId:D}/relations", new { targetId = Guid.NewGuid(), type = "relates_to" }),
                await client.DeleteAsync($"{workspace}/relations/{Guid.NewGuid():D}"),
                await client.GetAsync($"{path}/recovery"),
                await client.PostAsJsonAsync(path, create),
                await client.PutAsJsonAsync($"{path}/{articleId:D}", update),
                await client.PutAsJsonAsync($"{path}/{articleId:D}/parent",
                    new { parentId = (Guid?)null, expectedStructureVersion = 1 }),
                await client.PutAsJsonAsync($"{path}/{articleId:D}/status",
                    new { status = "archived", expectedStructureVersion = 1 }),
            })
            {
                var problem = await AssertProblemAsync(response, HttpStatusCode.NotFound, "urn:knowledge:problem:workspace-not-found");
                Assert.Equal("Workspace not found.", problem.RootElement.GetProperty("title").GetString());
            }
        }
    }

    [Fact]
    public async Task ScopedRoutes_HostedWithoutTrustedActorFailClosed()
    {
        await using var factory = new PostgreSqlDeniedArticleApiFactory();
        using var client = factory.CreateClient();
        var path = $"/api/workspaces/{Guid.NewGuid():D}/articles";
        var articlePath = $"{path}/{Guid.NewGuid():D}";
        foreach (var response in new[]
        {
            await client.GetAsync($"{path}?cursor=x&cursor=y"),
            await client.GetAsync($"{path}/search?q=denied"),
            await client.GetAsync(articlePath),
            await client.GetAsync($"{articlePath}/revisions/{Guid.NewGuid():D}"),
            await client.PostAsJsonAsync(path, new { title = "Denied", contentMarkdown = "" }),
            await client.PutAsJsonAsync(articlePath, new { expectedRevisionVersion = 1, title = "Denied", contentMarkdown = "" }),
        })
        {
            await AssertProblemAsync(response, HttpStatusCode.Forbidden, "urn:knowledge:problem:workspace-access-denied");
        }
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task ScopedRoutes_InterleaveNestedCreationAndAnotherWorkspaceRead(PersistenceProvider provider)
    {
        var firstId = LocalWorkspaceContext.PersonalWorkspaceId;
        var gate = new ChildSaveGate(firstId);
        await using var factory = new ArticleApiFactory(provider: provider, saveInterceptor: gate);
        using var firstClient = factory.CreateClient();
        using var secondClient = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();

        var firstPath = $"/api/workspaces/{firstId:D}/articles";
        using var parentResponse = await firstClient.PostAsJsonAsync(firstPath,
            new { title = "First root", contentMarkdown = "First workspace content" });
        Assert.Equal(HttpStatusCode.Created, parentResponse.StatusCode);
        using var parent = await ReadJsonAsync(parentResponse);
        var parentId = parent.RootElement.GetProperty("id").GetGuid();

        using var workspaceResponse = await secondClient.PostAsJsonAsync("/api/workspaces", new { name = "Second" });
        Assert.Equal(HttpStatusCode.Created, workspaceResponse.StatusCode);
        using var workspace = await ReadJsonAsync(workspaceResponse);
        var secondId = workspace.RootElement.GetProperty("id").GetGuid();
        var secondWorkspacePath = $"/api/workspaces/{secondId:D}";
        var secondPath = $"{secondWorkspacePath}/articles";
        using var secondRootResponse = await secondClient.PostAsJsonAsync(secondPath,
            new { title = "Second root", contentMarkdown = "Second workspace content" });
        Assert.Equal(HttpStatusCode.Created, secondRootResponse.StatusCode);
        using var secondRoot = await ReadJsonAsync(secondRootResponse);
        var secondRootId = secondRoot.RootElement.GetProperty("id").GetGuid();

        var pendingChild = firstClient.PostAsJsonAsync(firstPath,
            new { title = "First child", contentMarkdown = "Nested in the first workspace", parentId });
        try
        {
            await gate.SaveEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            using var selected = await secondClient.GetAsync(secondWorkspacePath, timeout.Token);
            Assert.Equal(HttpStatusCode.OK, selected.StatusCode);
            using var selectedWorkspace = await ReadJsonAsync(selected);
            Assert.Equal(secondId, selectedWorkspace.RootElement.GetProperty("id").GetGuid());

            using var rootsResponse = await secondClient.GetAsync(secondPath, timeout.Token);
            Assert.Equal(HttpStatusCode.OK, rootsResponse.StatusCode);
            using var roots = await ReadJsonAsync(rootsResponse);
            var root = Assert.Single(roots.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(secondRootId, root.GetProperty("id").GetGuid());
            Assert.Equal(secondId, root.GetProperty("workspaceId").GetGuid());

            using var read = await secondClient.GetAsync($"{secondPath}/{secondRootId:D}", timeout.Token);
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            using var article = await ReadJsonAsync(read);
            Assert.Equal("Second workspace content", CurrentRevision(article).GetProperty("contentMarkdown").GetString());
            Assert.False(pendingChild.IsCompleted);
        }
        finally
        {
            gate.Release();
        }

        using var childResponse = await pendingChild.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.Created, childResponse.StatusCode);
        using var child = await ReadJsonAsync(childResponse);
        var childId = child.RootElement.GetProperty("id").GetGuid();
        Assert.Equal(firstId, child.RootElement.GetProperty("workspaceId").GetGuid());
        Assert.Equal(parentId, child.RootElement.GetProperty("parentId").GetGuid());

        using var childrenResponse = await firstClient.GetAsync($"{firstPath}?parentId={parentId:D}");
        Assert.Equal(HttpStatusCode.OK, childrenResponse.StatusCode);
        using var children = await ReadJsonAsync(childrenResponse);
        Assert.Equal(childId, Assert.Single(children.RootElement.GetProperty("items").EnumerateArray())
            .GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task CreateReadAndUpdate_UseStableArticleContract()
    {
        await using var factory = new ArticleApiFactory();
        using var client = factory.CreateClient();

        var createResponse = await client.PostAsJsonAsync(
            "/api/articles",
            new { title = "First article", contentMarkdown = "# First article\n" });
        var created = await ReadJsonAsync(createResponse);

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        Assert.Equal("article", created.RootElement.GetProperty("type").GetString());
        Assert.Equal(1, CurrentRevision(created).GetProperty("version").GetInt32());
        Assert.Equal("# First article\n", CurrentRevision(created).GetProperty("contentMarkdown").GetString());
        Assert.EndsWith(
            created.RootElement.GetProperty("id").GetGuid().ToString("D"),
            createResponse.Headers.Location?.OriginalString,
            StringComparison.Ordinal);
        AssertUtcTimestamp(created.RootElement.GetProperty("createdAt").GetString());
        AssertUtcTimestamp(CurrentRevision(created).GetProperty("createdAt").GetString());

        var id = created.RootElement.GetProperty("id").GetGuid();
        var getResponse = await client.GetAsync($"/api/articles/{id:D}");
        var found = await ReadJsonAsync(getResponse);

        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        Assert.Equal(created.RootElement.GetRawText(), found.RootElement.GetRawText());

        var updateResponse = await client.PutAsJsonAsync(
            $"/api/articles/{id:D}",
            new
            {
                expectedRevisionVersion = 1,
                title = "Updated article",
                contentMarkdown = "# Updated\n",
            });
        var updated = await ReadJsonAsync(updateResponse);

        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        Assert.Equal(id, updated.RootElement.GetProperty("id").GetGuid());
        Assert.Equal(2, CurrentRevision(updated).GetProperty("version").GetInt32());
        Assert.Equal("Updated article", CurrentRevision(updated).GetProperty("title").GetString());
        Assert.NotEqual(
            CurrentRevision(created).GetProperty("id").GetGuid(),
            CurrentRevision(updated).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task ValidationAndMalformedInput_UseStableProblemDetails()
    {
        await using var factory = new ArticleApiFactory();
        using var client = factory.CreateClient();

        var validationResponse = await client.PostAsJsonAsync(
            "/api/articles",
            new { title = " ", contentMarkdown = (string?)null });
        var validation = await AssertProblemAsync(
            validationResponse,
            HttpStatusCode.BadRequest,
            "urn:knowledge:problem:validation");
        var errors = validation.RootElement.GetProperty("errors");
        Assert.True(errors.TryGetProperty("title", out _));
        Assert.True(errors.TryGetProperty("contentMarkdown", out _));

        using var malformedContent = new StringContent(
            "{ broken",
            Encoding.UTF8,
            "application/json");
        var malformedResponse = await client.PostAsync("/api/articles", malformedContent);
        var malformed = await AssertProblemAsync(
            malformedResponse,
            HttpStatusCode.BadRequest,
            "urn:knowledge:problem:validation");
        Assert.True(malformed.RootElement.GetProperty("errors").TryGetProperty("request", out _));

        var invalidIdResponse = await client.GetAsync("/api/articles/not-a-uuid");
        var invalidId = await AssertProblemAsync(
            invalidIdResponse,
            HttpStatusCode.BadRequest,
            "urn:knowledge:problem:validation");
        Assert.True(invalidId.RootElement.GetProperty("errors").TryGetProperty("id", out _));
        Assert.Contains(
            "canonical lowercase hyphenated UUID",
            invalidId.RootElement.GetProperty("errors").GetProperty("id")[0].GetString(),
            StringComparison.Ordinal);

        var nonCanonicalIdResponse = await client.GetAsync(
            $"/api/articles/{Guid.NewGuid().ToString("D").ToUpperInvariant()}");
        await AssertProblemAsync(
            nonCanonicalIdResponse,
            HttpStatusCode.BadRequest,
            "urn:knowledge:problem:validation");
    }

    [Fact]
    public async Task MissingAndStaleArticles_UseDocumentedProblems()
    {
        await using var factory = new ArticleApiFactory();
        using var client = factory.CreateClient();

        var missingResponse = await client.GetAsync($"/api/articles/{Guid.NewGuid():D}");
        await AssertProblemAsync(
            missingResponse,
            HttpStatusCode.NotFound,
            "urn:knowledge:problem:article-not-found");

        var createResponse = await client.PostAsJsonAsync(
            "/api/articles",
            new { title = "Article", contentMarkdown = "Initial" });
        var created = await ReadJsonAsync(createResponse);
        var id = created.RootElement.GetProperty("id").GetGuid();

        var firstUpdate = await client.PutAsJsonAsync(
            $"/api/articles/{id:D}",
            new { expectedRevisionVersion = 1, title = "First edit", contentMarkdown = "First" });
        Assert.Equal(HttpStatusCode.OK, firstUpdate.StatusCode);

        var staleUpdate = await client.PutAsJsonAsync(
            $"/api/articles/{id:D}",
            new { expectedRevisionVersion = 1, title = "Stale edit", contentMarkdown = "Stale" });
        var conflict = await AssertProblemAsync(
            staleUpdate,
            HttpStatusCode.Conflict,
            "urn:knowledge:problem:revision-conflict");
        Assert.Equal(2, conflict.RootElement.GetProperty("currentRevisionVersion").GetInt32());
        Assert.False(conflict.RootElement.TryGetProperty("contentMarkdown", out _));
    }

    [Fact]
    public async Task AnotherWorkspace_CannotDiscoverOrUpdateArticle()
    {
        await using var localFactory = new ArticleApiFactory();
        using var localClient = localFactory.CreateClient();
        var createResponse = await localClient.PostAsJsonAsync(
            "/api/articles",
            new { title = "Private", contentMarkdown = "Secret" });
        var created = await ReadJsonAsync(createResponse);
        var id = created.RootElement.GetProperty("id").GetGuid();

        var otherOwnerId = Guid.NewGuid();
        var otherWorkspaceId = Guid.NewGuid();
        await using (var scope = localFactory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            var now = DateTimeOffset.UtcNow;
            database.AddRange(
                new User(otherOwnerId, "Other owner", now),
                new Workspace(otherWorkspaceId, "Other workspace", otherOwnerId, now),
                new Membership(otherWorkspaceId, otherOwnerId, MembershipRole.Owner, now));
            await database.SaveChangesAsync();
        }

        await using var otherFactory = new ArticleApiFactory(
            new FixedWorkspaceContext(otherWorkspaceId, otherOwnerId),
            localFactory.DatabasePath);
        using var otherClient = otherFactory.CreateClient();

        var otherCreate = await otherClient.PostAsJsonAsync(
            "/api/articles",
            new { title = "Other private article", contentMarkdown = "Other secret" });
        Assert.Equal(HttpStatusCode.Created, otherCreate.StatusCode);
        var otherCreated = await ReadJsonAsync(otherCreate);
        var otherId = otherCreated.RootElement.GetProperty("id").GetGuid();

        var readResponse = await otherClient.GetAsync($"/api/articles/{id:D}");
        await AssertProblemAsync(
            readResponse,
            HttpStatusCode.NotFound,
            "urn:knowledge:problem:article-not-found");

        var updateResponse = await otherClient.PutAsJsonAsync(
            $"/api/articles/{id:D}",
            new { expectedRevisionVersion = 1, title = "Changed", contentMarkdown = "Leaked" });
        await AssertProblemAsync(
            updateResponse,
            HttpStatusCode.NotFound,
            "urn:knowledge:problem:article-not-found");

        var missingResponse = await otherClient.GetAsync($"/api/articles/{Guid.NewGuid():D}");
        var missing = await ReadJsonAsync(missingResponse);
        foreach (var response in new[] { readResponse, updateResponse })
        {
            var problem = await ReadJsonAsync(response);
            Assert.Equal(
                missing.RootElement.GetProperty("title").GetString(),
                problem.RootElement.GetProperty("title").GetString());
            Assert.Equal(
                new[] { "status", "title", "traceId", "type" },
                problem.RootElement.EnumerateObject().Select(property => property.Name).Order());
        }

        // Both persisted workspaces can access their own Article but not the other's.
        var reverseRead = await localClient.GetAsync($"/api/articles/{otherId:D}");
        Assert.Equal(HttpStatusCode.NotFound, reverseRead.StatusCode);
        var reverseWrite = await localClient.PutAsJsonAsync(
            $"/api/articles/{otherId:D}",
            new { expectedRevisionVersion = 1, title = "Guessed", contentMarkdown = "Guessed" });
        Assert.Equal(HttpStatusCode.NotFound, reverseWrite.StatusCode);
        var unchanged = await ReadJsonAsync(await localClient.GetAsync($"/api/articles/{id:D}"));
        Assert.Equal(created.RootElement.GetRawText(), unchanged.RootElement.GetRawText());
        var otherUnchanged = await ReadJsonAsync(await otherClient.GetAsync($"/api/articles/{otherId:D}"));
        Assert.Equal(otherCreated.RootElement.GetRawText(), otherUnchanged.RootElement.GetRawText());
        await using var verificationScope = localFactory.Services.CreateAsyncScope();
        var verificationDatabase = verificationScope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        Assert.Equal(2, await verificationDatabase.KnowledgeRevisions.CountAsync());
    }

    [Fact]
    public async Task UnresolvedTrustedWorkspace_ReturnsAccessDeniedProblem()
    {
        await using var factory = new ArticleApiFactory(new DeniedWorkspaceContext());
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/api/articles/{Guid.NewGuid():D}");

        await AssertProblemAsync(
            response,
            HttpStatusCode.Forbidden,
            "urn:knowledge:problem:workspace-access-denied");
    }

    [Fact]
    public async Task PostgreSqlWithoutAuthentication_DeniesBeforeRouteAndBodyValidation()
    {
        await using var factory = new PostgreSqlDeniedArticleApiFactory();
        using var client = factory.CreateClient();

        var invalidIdResponse = await client.GetAsync("/api/articles/not-a-uuid");
        await AssertProblemAsync(
            invalidIdResponse,
            HttpStatusCode.Forbidden,
            "urn:knowledge:problem:workspace-access-denied");

        using var malformedContent = new StringContent(
            "{ broken",
            Encoding.UTF8,
            "application/json");
        var malformedResponse = await client.PostAsync("/api/articles", malformedContent);
        await AssertProblemAsync(
            malformedResponse,
            HttpStatusCode.Forbidden,
            "urn:knowledge:problem:workspace-access-denied");
    }

    [Fact]
    public async Task CancelledRequest_ReachesPersistenceAndDoesNotPersistArticle()
    {
        await using var factory = new ArticleApiFactory();
        using var client = factory.CreateClient();
        var probe = factory.Services.GetRequiredService<CancellationProbeInterceptor>();
        probe.BlockNextSave = true;
        using var cancellation = new CancellationTokenSource();
        var request = client.PostAsJsonAsync(
            "/api/articles",
            new { title = "Cancelled", contentMarkdown = "Must not persist" },
            cancellation.Token);

        await probe.SaveEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        Assert.Empty(await dbContext.KnowledgeNodes.AsNoTracking().ToListAsync());
        Assert.Empty(await dbContext.KnowledgeRevisions.AsNoTracking().ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PersistenceFailure_RedactsLogsAndResponseAndRollsBack(bool failCreate)
    {
        const string privateContent = "PRIVATE-CONTENT-9f1c7e";
        await using var factory = new ArticleApiFactory();
        using var client = factory.CreateClient();
        var created = await ReadJsonAsync(await client.PostAsJsonAsync(
            "/api/articles",
            new { title = privateContent, contentMarkdown = privateContent }));
        var id = created.RootElement.GetProperty("id").GetGuid();
        Assert.DoesNotContain(factory.Logs.Entries,
            entry => entry.Contains(privateContent, StringComparison.Ordinal));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            // Database exception messages can contain stored data even with sensitive logging off.
            await database.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER FailPrivateArticleUpdate
                BEFORE UPDATE OF "CurrentRevisionId" ON "KnowledgeNodes"
                BEGIN
                    SELECT RAISE(ABORT, 'PRIVATE-CONTENT-9f1c7e');
                END;
                """);
        }

        factory.Logs.Entries.Clear();
        var response = failCreate
            ? await client.PostAsJsonAsync(
                "/api/articles", new { title = privateContent, contentMarkdown = privateContent })
            : await client.PutAsJsonAsync(
                $"/api/articles/{id:D}",
                new { expectedRevisionVersion = 1, title = privateContent, contentMarkdown = privateContent });
        var problem = await ReadJsonAsync(response);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(
            new[] { "status", "title", "traceId", "type" },
            problem.RootElement.EnumerateObject().Select(property => property.Name).Order());
        Assert.DoesNotContain(privateContent, problem.RootElement.GetRawText(), StringComparison.Ordinal);
        Assert.NotEmpty(factory.Logs.Entries);
        Assert.DoesNotContain(factory.Logs.Entries,
            entry => entry.Contains(privateContent, StringComparison.Ordinal));
        Assert.Contains(factory.Logs.Entries,
            entry => entry.Contains(problem.RootElement.GetProperty("traceId").GetString()!, StringComparison.Ordinal));

        await using var verificationScope = factory.Services.CreateAsyncScope();
        var verificationDatabase = verificationScope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        Assert.Equal(1, await verificationDatabase.KnowledgeRevisions.CountAsync());
        Assert.Equal(1, await verificationDatabase.KnowledgeNodes.CountAsync());
        var unchanged = await ReadJsonAsync(await client.GetAsync($"/api/articles/{id:D}"));
        Assert.Equal(created.RootElement.GetRawText(), unchanged.RootElement.GetRawText());
    }

    private static JsonElement CurrentRevision(JsonDocument document) =>
        document.RootElement.GetProperty("currentRevision");

    private static async Task<JsonDocument> AssertProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode status,
        string type)
    {
        var problem = await ReadJsonAsync(response);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(type, problem.RootElement.GetProperty("type").GetString());
        Assert.Equal((int)status, problem.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(problem.RootElement.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(problem.RootElement.GetProperty("traceId").GetString()));
        string[] allowedFields = type switch
        {
            "urn:knowledge:problem:validation" => ["errors", "status", "title", "traceId", "type"],
            "urn:knowledge:problem:revision-conflict" => ["currentRevisionVersion", "status", "title", "traceId", "type"],
            "urn:knowledge:problem:structure-conflict" => ["currentStructureVersion", "status", "title", "traceId", "type"],
            "urn:knowledge:problem:relation-conflict" => ["reason", "status", "title", "traceId", "type"],
            "urn:knowledge:problem:workspace-export-incomplete" => ["articleId", "detail", "status", "title", "traceId", "type"],
            _ => ["status", "title", "traceId", "type"],
        };
        Assert.Equal(allowedFields,
            problem.RootElement.EnumerateObject().Select(property => property.Name).Order());
        return problem;
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    private static void AssertUtcTimestamp(string? value)
    {
        Assert.NotNull(value);
        Assert.EndsWith("Z", value, StringComparison.Ordinal);
        Assert.True(DateTimeOffset.TryParse(value, out _));
    }

    private sealed class ArticleApiFactory : WebApplicationFactory<Program>
    {
        private readonly IWorkspaceContext? workspaceContext;
        private readonly bool ownsDatabase;
        private readonly PersistenceProvider provider;

        public ArticleApiFactory(
            IWorkspaceContext? workspaceContext = null,
            string? databasePath = null,
            PersistenceProvider provider = PersistenceProvider.Sqlite,
            SaveChangesInterceptor? saveInterceptor = null)
        {
            this.workspaceContext = workspaceContext;
            this.provider = provider;
            SaveInterceptor = saveInterceptor;
            ownsDatabase = databasePath is null;
            DatabasePath = databasePath ?? Path.Combine(
                Path.GetTempPath(),
                $"knowledge-article-api-{Guid.NewGuid():N}.db");
        }

        public string DatabasePath { get; }

        public CapturedLogs Logs { get; } = new();

        private SaveChangesInterceptor? SaveInterceptor { get; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureLogging(logging => logging.AddProvider(Logs));
            if (provider == PersistenceProvider.PostgreSql)
            {
                var connectionString = Environment.GetEnvironmentVariable("KNOWLEDGE_TEST_POSTGRES");
                Assert.False(string.IsNullOrWhiteSpace(connectionString),
                    "scripts/verify.sh --integration configures PostgreSQL.");
                builder.UseSetting("Persistence:Provider", "PostgreSql");
                builder.UseSetting("Persistence:PostgreSqlConnectionString", connectionString);
                builder.ConfigureServices(services =>
                {
                    if (SaveInterceptor is not null)
                    {
                        services.AddDbContext<PostgreSqlKnowledgeDbContext>(options =>
                            options.AddInterceptors(SaveInterceptor));
                    }

                    services.AddScoped<LocalWorkspaceContext>();
                    services.AddScoped<IWorkspaceContext>(sp => sp.GetRequiredService<LocalWorkspaceContext>());
                    services.AddScoped<ITrustedActorContext>(sp => sp.GetRequiredService<LocalWorkspaceContext>());
                });
                return;
            }

            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Persistence:Provider"] = "Sqlite",
                    ["Persistence:SqliteConnectionString"] = $"Data Source={DatabasePath}",
                }));

            builder.ConfigureServices(services =>
            {
                services.AddSingleton<CancellationProbeInterceptor>();
                services.AddDbContext<SqliteKnowledgeDbContext>((serviceProvider, options) =>
                {
                    options.AddInterceptors(
                        serviceProvider.GetRequiredService<CancellationProbeInterceptor>());
                    if (SaveInterceptor is not null)
                    {
                        options.AddInterceptors(SaveInterceptor);
                    }
                });

                if (workspaceContext is not null)
                {
                    services.RemoveAll<IWorkspaceContext>();
                    services.AddScoped(_ => workspaceContext);
                }
            });
        }

        public async Task SeedPostgreSqlAsync()
        {
            if (provider != PersistenceProvider.PostgreSql)
            {
                return;
            }

            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            await db.Database.EnsureDeletedAsync();
            await db.Database.MigrateAsync();
            var now = DateTimeOffset.UtcNow;
            var ownerId = LocalWorkspaceContext.OwnerId;
            var workspaceId = LocalWorkspaceContext.PersonalWorkspaceId;
            db.AddRange(
                new User(ownerId, "Test owner", now),
                new Workspace(workspaceId, "Test workspace", ownerId, now),
                new Membership(workspaceId, ownerId, MembershipRole.Owner, now));
            await db.SaveChangesAsync();
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            if (ownsDatabase)
            {
                File.Delete(DatabasePath);
                File.Delete($"{DatabasePath}-shm");
                File.Delete($"{DatabasePath}-wal");
            }

            GC.SuppressFinalize(this);
        }
    }

    private sealed class ChildSaveGate(Guid workspaceId) : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource SaveEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => release.TrySetResult();

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<KnowledgeNode>().Any(entry =>
                entry.State == EntityState.Added &&
                entry.Entity.WorkspaceId == workspaceId &&
                entry.Entity.ParentId is not null))
            {
                SaveEntered.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }

    private sealed class PostgreSqlDeniedArticleApiFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Persistence:Provider", "PostgreSql");
            builder.UseSetting(
                "Persistence:PostgreSqlConnectionString",
                "Host=127.0.0.1;Port=1;Database=unavailable;Username=none;Password=none;Timeout=1");
        }
    }

    private sealed class CapturedLogs : ILoggerProvider
    {
        public ConcurrentQueue<string> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new CaptureLogger(Entries);

        public void Dispose() { }

        private sealed class CaptureLogger(ConcurrentQueue<string> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
                Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Enqueue($"{formatter(state, exception)} {exception}");
        }
    }

    private sealed record FixedWorkspaceContext(Guid WorkspaceId, Guid ActorId) : IWorkspaceContext;

    private sealed class DeniedWorkspaceContext : IWorkspaceContext
    {
        public Guid WorkspaceId => throw new WorkspaceAccessDeniedException();

        public Guid ActorId => throw new WorkspaceAccessDeniedException();
    }

    private sealed class CancellationProbeInterceptor : SaveChangesInterceptor
    {
        public TaskCompletionSource SaveEntered { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public bool BlockNextSave { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (BlockNextSave)
            {
                BlockNextSave = false;
                SaveEntered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return result;
        }
    }
}
