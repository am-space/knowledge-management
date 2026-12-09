using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Workspaces.Domain;
using Knowledge.Server.Workspaces.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Knowledge.Server.IntegrationTests;

public sealed class WorkspaceEndpointTests
{
    [Fact]
    public async Task WorkspaceRoutes_CreateListGetRenameAndKeepLegacyDefault()
    {
        await using var factory = new WorkspaceApiFactory();
        using var client = factory.CreateClient();

        var legacyCreate = await client.PostAsJsonAsync("/api/articles", new
        {
            title = "Original",
            contentMarkdown = "# Original\n",
        });
        Assert.Equal(HttpStatusCode.Created, legacyCreate.StatusCode);
        var legacy = await ReadJsonAsync(legacyCreate);

        var createdResponse = await client.PostAsJsonAsync("/api/workspaces", new
        {
            name = " Second ",
            createdBy = Guid.NewGuid(),
            ownerId = Guid.NewGuid(),
        });
        Assert.Equal(HttpStatusCode.Created, createdResponse.StatusCode);
        var created = await ReadJsonAsync(createdResponse);
        var id = created.RootElement.GetProperty("id").GetGuid();
        Assert.Equal("Second", created.RootElement.GetProperty("name").GetString());
        Assert.Equal(LocalWorkspaceContext.OwnerId, created.RootElement.GetProperty("createdBy").GetGuid());
        Assert.Equal($"/api/workspaces/{id:D}", createdResponse.Headers.Location?.OriginalString);
        Assert.Equal(["createdAt", "createdBy", "id", "name"],
            created.RootElement.EnumerateObject().Select(property => property.Name).Order());

        var listed = await ReadJsonAsync(await client.GetAsync("/api/workspaces?pageSize=1"));
        Assert.Equal(LocalWorkspaceContext.PersonalWorkspaceId,
            listed.RootElement.GetProperty("defaultWorkspaceId").GetGuid());
        Assert.Single(listed.RootElement.GetProperty("items").EnumerateArray());
        var cursor = listed.RootElement.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrWhiteSpace(cursor));
        var secondPage = await ReadJsonAsync(await client.GetAsync(
            $"/api/workspaces?pageSize=1&cursor={Uri.EscapeDataString(cursor)}"));
        Assert.Single(secondPage.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, secondPage.RootElement.GetProperty("nextCursor").ValueKind);

        var get = await ReadJsonAsync(await client.GetAsync($"/api/workspaces/{id:D}"));
        Assert.Equal(id, get.RootElement.GetProperty("id").GetGuid());
        var renamedResponse = await client.PutAsJsonAsync($"/api/workspaces/{id:D}", new { name = " Renamed " });
        Assert.Equal(HttpStatusCode.OK, renamedResponse.StatusCode);
        var renamed = await ReadJsonAsync(renamedResponse);
        Assert.Equal("Renamed", renamed.RootElement.GetProperty("name").GetString());
        Assert.Equal(created.RootElement.GetProperty("createdAt").GetString(),
            renamed.RootElement.GetProperty("createdAt").GetString());

        var legacyGet = await ReadJsonAsync(await client.GetAsync(
            $"/api/articles/{legacy.RootElement.GetProperty("id").GetGuid():D}"));
        Assert.Equal(legacy.RootElement.GetRawText(), legacyGet.RootElement.GetRawText());
    }

    [Fact]
    public async Task WorkspaceExport_DownloadsVersionedJsonWithExactMarkdown()
    {
        await using var factory = new WorkspaceApiFactory();
        using var client = factory.CreateClient();
        using var created = await client.PostAsJsonAsync("/api/workspaces", new { name = "Project" });
        using var workspace = await ReadJsonAsync(created);
        var id = workspace.RootElement.GetProperty("id").GetGuid();
        var path = $"/api/workspaces/{id:D}";
        const string markdown = "# Café 🌲\r\n\r\n- Exact  \n";
        using var added = await client.PostAsJsonAsync($"{path}/articles", new { title = "Readme", contentMarkdown = markdown });
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        using var article = await ReadJsonAsync(added);

        using var response = await client.GetAsync($"{path}/export");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal($"workspace-{id:D}.json", response.Content.Headers.ContentDisposition?.FileName);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = await ReadJsonAsync(response);
        var export = json.RootElement;
        Assert.Equal(new[] { "articles", "formatVersion", "relations", "revisions", "structureChanges", "workspace" },
            export.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(1, export.GetProperty("formatVersion").GetInt32());
        Assert.True(JsonElement.DeepEquals(workspace.RootElement, export.GetProperty("workspace")));
        var exportedArticle = Assert.Single(export.GetProperty("articles").EnumerateArray());
        Assert.Equal(article.RootElement.GetProperty("id").GetGuid(), exportedArticle.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, exportedArticle.GetProperty("parentId").ValueKind);
        Assert.Equal(JsonValueKind.Null, exportedArticle.GetProperty("initialParentId").ValueKind);
        var revision = Assert.Single(export.GetProperty("revisions").EnumerateArray());
        Assert.Equal(exportedArticle.GetProperty("currentRevisionId").GetGuid(), revision.GetProperty("id").GetGuid());
        Assert.Equal(markdown, revision.GetProperty("contentMarkdown").GetString());
    }

    [Fact]
    public async Task WorkspaceExport_ReportsMissingCurrentRevisionWithoutSendingAnAttachment()
    {
        await using var factory = new WorkspaceApiFactory();
        using var client = factory.CreateClient();
        var workspaceId = LocalWorkspaceContext.PersonalWorkspaceId;
        var path = $"/api/workspaces/{workspaceId:D}";
        using var created = await client.PostAsJsonAsync($"{path}/articles", new
        {
            title = "Incomplete article",
            contentMarkdown = "Private draft",
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var article = await ReadJsonAsync(created);
        var articleId = article.RootElement.GetProperty("id").GetGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "KnowledgeNodes" SET "CurrentRevisionId" = NULL
                WHERE "Id" = {articleId} AND "WorkspaceId" = {workspaceId}
                """);
        }

        using var response = await client.GetAsync($"{path}/export");
        using var problem = await AssertProblemAsync(response, HttpStatusCode.Conflict,
            "urn:knowledge:problem:workspace-export-incomplete");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Null(response.Content.Headers.ContentDisposition);
        Assert.Equal("An Article is missing its current revision.", problem.RootElement.GetProperty("detail").GetString());
        Assert.Equal(articleId, problem.RootElement.GetProperty("articleId").GetGuid());
        Assert.DoesNotContain("Private draft", problem.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkspaceExport_ReportsHierarchyReferencesToAnUnsupportedNode(bool historicReferenceOnly)
    {
        await using var factory = new WorkspaceApiFactory();
        using var client = factory.CreateClient();
        var workspaceId = LocalWorkspaceContext.PersonalWorkspaceId;
        var path = $"/api/workspaces/{workspaceId:D}";
        using var createdParent = await client.PostAsJsonAsync($"{path}/articles", new { title = "Parent", contentMarkdown = "" });
        Assert.Equal(HttpStatusCode.Created, createdParent.StatusCode);
        using var parent = await ReadJsonAsync(createdParent);
        var parentId = parent.RootElement.GetProperty("id").GetGuid();
        using var createdChild = await client.PostAsJsonAsync($"{path}/articles", new
        {
            title = "Child",
            contentMarkdown = "",
            parentId = historicReferenceOnly ? (Guid?)null : parentId,
        });
        Assert.Equal(HttpStatusCode.Created, createdChild.StatusCode);
        using var child = await ReadJsonAsync(createdChild);
        var childId = child.RootElement.GetProperty("id").GetGuid();
        if (historicReferenceOnly)
        {
            var parentPath = $"{path}/articles/{childId:D}/parent";
            using var moveUnderParent = await client.PutAsJsonAsync(parentPath, new { parentId, expectedStructureVersion = 1 });
            Assert.Equal(HttpStatusCode.OK, moveUnderParent.StatusCode);
            using var moveToRoot = await client.PutAsJsonAsync(parentPath, new
            {
                parentId = (Guid?)null,
                expectedStructureVersion = 2,
            });
            Assert.Equal(HttpStatusCode.OK, moveToRoot.StatusCode);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "KnowledgeNodes" SET "Type" = 'Folder'
                WHERE "Id" = {parentId} AND "WorkspaceId" = {workspaceId}
                """);
        }

        using var response = await client.GetAsync($"{path}/export");
        using var problem = await AssertProblemAsync(response, HttpStatusCode.Conflict,
            "urn:knowledge:problem:workspace-export-incomplete");
        Assert.Null(response.Content.Headers.ContentDisposition);
        Assert.Equal("An Article's hierarchy or structure history references a node outside the export.",
            problem.RootElement.GetProperty("detail").GetString());
        Assert.Equal(childId, problem.RootElement.GetProperty("articleId").GetGuid());
    }

    [Fact]
    public async Task WorkspaceRoutes_DenyNonownersWithoutDisclosingWorkspace()
    {
        await using var factory = new WorkspaceApiFactory();
        using var client = factory.CreateClient();
        _ = await client.GetAsync("/api/workspaces");

        var foreignId = Guid.NewGuid();
        var viewerId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            var otherId = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            db.Users.Add(new User(otherId, "Other", now));
            db.Workspaces.AddRange(
                new Workspace(foreignId, "Foreign name", otherId, now),
                new Workspace(viewerId, "Viewer only", LocalWorkspaceContext.OwnerId, now));
            db.Memberships.AddRange(
                new Membership(foreignId, otherId, MembershipRole.Owner, now),
                new Membership(foreignId, LocalWorkspaceContext.OwnerId, MembershipRole.Editor, now),
                new Membership(viewerId, LocalWorkspaceContext.OwnerId, MembershipRole.Viewer, now));
            await db.SaveChangesAsync();
        }

        var absentId = Guid.NewGuid();
        foreach (var id in new[] { foreignId, viewerId, absentId })
        {
            var get = await AssertProblemAsync(await client.GetAsync($"/api/workspaces/{id:D}"),
                HttpStatusCode.NotFound, "urn:knowledge:problem:workspace-not-found");
            Assert.DoesNotContain("Foreign name", get.RootElement.GetRawText(), StringComparison.Ordinal);
            using var export = await client.GetAsync($"/api/workspaces/{id:D}/export");
            using var exportProblem = await AssertProblemAsync(export,
                HttpStatusCode.NotFound, "urn:knowledge:problem:workspace-not-found");
            Assert.False(exportProblem.RootElement.TryGetProperty("articles", out _));
            await AssertProblemAsync(await client.PutAsJsonAsync(
                    $"/api/workspaces/{id:D}", new { name = "Attempt" }),
                HttpStatusCode.NotFound, "urn:knowledge:problem:workspace-not-found");
        }

        var listed = await ReadJsonAsync(await client.GetAsync("/api/workspaces"));
        Assert.Single(listed.RootElement.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task WorkspaceRoutes_ValidateNameIdsAndPagination()
    {
        await using var factory = new WorkspaceApiFactory();
        using var client = factory.CreateClient();

        var invalidName = await AssertProblemAsync(
            await client.PostAsJsonAsync("/api/workspaces", new { name = " " }),
            HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
        Assert.True(invalidName.RootElement.GetProperty("errors").TryGetProperty("name", out _));
        foreach (string? name in new[] { null, new string('x', Workspace.MaxNameLength + 1) })
        {
            var problem = await AssertProblemAsync(
                await client.PostAsJsonAsync("/api/workspaces", new { name }),
                HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("name", out _));
        }
        var invalidId = await AssertProblemAsync(await client.GetAsync("/api/workspaces/invalid"),
            HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
        Assert.True(invalidId.RootElement.GetProperty("errors").TryGetProperty("workspaceId", out _));
        using var invalidExport = await AssertProblemAsync(await client.GetAsync("/api/workspaces/invalid/export"),
            HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
        Assert.True(invalidExport.RootElement.GetProperty("errors").TryGetProperty("workspaceId", out _));
        foreach (var query in new[] { "pageSize=0", "pageSize=101", "pageSize=x",
                     "pageSize=1&pageSize=2", "cursor=", "cursor=x", "cursor=x&cursor=y" })
        {
            var problem = await AssertProblemAsync(await client.GetAsync($"/api/workspaces?{query}"),
                HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty(
                query.StartsWith("cursor", StringComparison.Ordinal) ? "cursor" : "pageSize", out _));
        }
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    public async Task WorkspaceWrites_WithEmptyJsonBody_ReturnProblemDetailsInProduction(string method)
    {
        await using var baseFactory = new WorkspaceApiFactory();
        await using var factory = baseFactory.WithWebHostBuilder(builder => builder.UseEnvironment(Environments.Production));
        using var client = factory.CreateClient();
        var path = method == "POST"
            ? "/api/workspaces"
            : $"/api/workspaces/{LocalWorkspaceContext.PersonalWorkspaceId:D}";
        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = new StringContent(string.Empty, Encoding.UTF8, "application/json"),
        };

        using var response = await client.SendAsync(request);

        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("request", out _));
    }

    [Fact]
    public async Task WorkspaceList_RejectsCursorWithoutCreationTimestamp()
    {
        await using var factory = new WorkspaceApiFactory();
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/api/workspaces", new { name = "Second" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var firstPage = await ReadJsonAsync(await client.GetAsync("/api/workspaces?pageSize=1"));
        var cursor = firstPage.RootElement.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        var state = JsonNode.Parse(WebEncoders.Base64UrlDecode(cursor))!.AsObject();
        Assert.True(state.Remove("CreatedAt"));
        var incompleteCursor = WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(state));

        var problem = await AssertProblemAsync(
            await client.GetAsync($"/api/workspaces?pageSize=1&cursor={incompleteCursor}"),
            HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("cursor", out _));
    }

    [Fact]
    public async Task WorkspaceList_DeniesMissingDefaultMembership_ButExplicitOwnedGetWorks()
    {
        await using var factory = new WorkspaceApiFactory();
        using var client = factory.CreateClient();
        var created = await ReadJsonAsync(await client.PostAsJsonAsync(
            "/api/workspaces", new { name = "Second" }));
        var secondId = created.RootElement.GetProperty("id").GetGuid();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            db.Memberships.Remove(await db.Memberships.SingleAsync(membership =>
                membership.WorkspaceId == LocalWorkspaceContext.PersonalWorkspaceId &&
                membership.UserId == LocalWorkspaceContext.OwnerId));
            await db.SaveChangesAsync();
        }

        foreach (var query in new[] { "", "?cursor=x&cursor=y" })
        {
            var problem = await AssertProblemAsync(await client.GetAsync($"/api/workspaces{query}"),
                HttpStatusCode.Forbidden, "urn:knowledge:problem:workspace-access-denied");
            Assert.Equal("Workspace access denied.", problem.RootElement.GetProperty("title").GetString());
        }

        var explicitGet = await client.GetAsync($"/api/workspaces/{secondId:D}");
        Assert.Equal(HttpStatusCode.OK, explicitGet.StatusCode);
    }

    [Fact]
    public async Task HostedProfileWithoutTrustedActor_DeniesWorkspaceRoutes()
    {
        await using var factory = new DeniedWorkspaceApiFactory();
        using var client = factory.CreateClient();
        foreach (var response in new[]
        {
            await client.GetAsync("/api/workspaces"),
            await client.GetAsync("/api/workspaces?cursor=x&cursor=y"),
            await client.PostAsJsonAsync("/api/workspaces", new { name = "Denied" }),
            await client.GetAsync($"/api/workspaces/{Guid.NewGuid():D}"),
            await client.GetAsync($"/api/workspaces/{Guid.NewGuid():D}/export"),
            await client.PostAsJsonAsync($"/api/workspaces/{Guid.NewGuid():D}/import", new { formatVersion = 1 }),
        })
        {
            var problem = await AssertProblemAsync(response, HttpStatusCode.Forbidden,
                "urn:knowledge:problem:workspace-access-denied");
            Assert.Equal("A trusted actor is required.", problem.RootElement.GetProperty("title").GetString());
        }
    }

    private static async Task<JsonDocument> AssertProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode status,
        string type)
    {
        Assert.Equal(status, response.StatusCode);
        var document = await ReadJsonAsync(response);
        Assert.Equal(type, document.RootElement.GetProperty("type").GetString());
        Assert.Equal((int)status, document.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(document.RootElement.GetProperty("traceId").GetString()));
        return document;
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    private sealed class WorkspaceApiFactory : WebApplicationFactory<Program>
    {
        private readonly string databasePath = Path.Combine(
            Path.GetTempPath(), $"knowledge-workspace-api-{Guid.NewGuid():N}.db");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Persistence:Provider"] = "Sqlite",
                    ["Persistence:SqliteConnectionString"] = $"Data Source={databasePath}",
                }));
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            File.Delete(databasePath);
            File.Delete($"{databasePath}-shm");
            File.Delete($"{databasePath}-wal");
            GC.SuppressFinalize(this);
        }
    }

    private sealed class DeniedWorkspaceApiFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Persistence:Provider", "PostgreSql");
            builder.UseSetting("Persistence:PostgreSqlConnectionString",
                "Host=127.0.0.1;Port=1;Database=unavailable;Username=none;Password=none;Timeout=1");
        }
    }
}
