using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Workspaces.Domain;
using Knowledge.Server.Workspaces.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Knowledge.Server.IntegrationTests;

public sealed partial class ArticleMcpTests
{
    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task DiscoversAllToolsAndSharesTheArticleWorkflowWithHttp(PersistenceProvider provider)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await using var factory = new LocalMcpFactory(articleProvider: provider);
        using var http = factory.CreateClient();
        await factory.SeedPostgreSqlAsync(timeout.Token);
        await using var mcp = await ConnectAsync(http, timeout.Token);

        var tools = await mcp.ListToolsAsync(cancellationToken: timeout.Token);
        AssertToolSchemas(tools);

        var parent = ReadSuccess(await mcp.CallToolAsync("create_knowledge", new Dictionary<string, object?>
        {
            ["title"] = "Root",
            ["contentMarkdown"] = "",
        }, cancellationToken: timeout.Token));
        var parentId = parent.GetProperty("id").GetGuid();
        Assert.Equal(JsonValueKind.Null, parent.GetProperty("parentId").ValueKind);
        Assert.Equal(LocalWorkspaceContext.OwnerId, parent.GetProperty("createdBy").GetGuid());
        Assert.Equal(LocalWorkspaceContext.PersonalWorkspaceId, parent.GetProperty("workspaceId").GetGuid());
        Assert.Equal("", Revision(parent).GetProperty("contentMarkdown").GetString());

        const string initialMarkdown = "# Initial\r\n\r\n- café  \r\n";
        const string editedMarkdown = "# Agent edit\n\n- Exact **Markdown**  \n";
        var child = ReadSuccess(await mcp.CallToolAsync("create_knowledge", new Dictionary<string, object?>
        {
            ["title"] = " Child ",
            ["contentMarkdown"] = initialMarkdown,
            ["parentId"] = parentId,
        }, cancellationToken: timeout.Token));
        var childId = child.GetProperty("id").GetGuid();
        var childPath = $"/api/workspaces/{LocalWorkspaceContext.PersonalWorkspaceId:D}/articles/{childId:D}";
        var originalRevisionId = Revision(child).GetProperty("id").GetGuid();
        Assert.Equal(parentId, child.GetProperty("parentId").GetGuid());
        Assert.Equal("Child", Revision(child).GetProperty("title").GetString());
        Assert.Equal(1, Revision(child).GetProperty("version").GetInt32());
        Assert.Equal(initialMarkdown, Revision(child).GetProperty("contentMarkdown").GetString());
        Assert.True(JsonElement.DeepEquals(child, await http.GetFromJsonAsync<JsonElement>(childPath, timeout.Token)));

        var read = ReadSuccess(await mcp.CallToolAsync("get_knowledge", new Dictionary<string, object?> { ["id"] = childId },
            cancellationToken: timeout.Token));
        Assert.True(JsonElement.DeepEquals(child, read));

        var edit = new Dictionary<string, object?>
        {
            ["id"] = childId,
            ["expectedRevisionVersion"] = 1,
            ["title"] = "Edited Child",
            ["contentMarkdown"] = editedMarkdown,
        };
        var edited = ReadSuccess(await mcp.CallToolAsync("update_knowledge", edit, cancellationToken: timeout.Token));
        Assert.Equal(childId, edited.GetProperty("id").GetGuid());
        Assert.Equal(parentId, edited.GetProperty("parentId").GetGuid());
        Assert.Equal(2, Revision(edited).GetProperty("version").GetInt32());
        Assert.NotEqual(originalRevisionId, Revision(edited).GetProperty("id").GetGuid());
        Assert.Equal(editedMarkdown, Revision(edited).GetProperty("contentMarkdown").GetString());
        Assert.True(JsonElement.DeepEquals(edited, await http.GetFromJsonAsync<JsonElement>(childPath, timeout.Token)));

        edit["contentMarkdown"] = "Stale edit";
        var stale = ReadError(await mcp.CallToolAsync("update_knowledge", edit, cancellationToken: timeout.Token), "revision-conflict");
        using var staleHttp = await http.PutAsJsonAsync(childPath,
            new { title = "Edited Child", contentMarkdown = "Stale edit", expectedRevisionVersion = 1 }, timeout.Token);
        Assert.Equal(HttpStatusCode.Conflict, staleHttp.StatusCode);
        var staleProblem = await staleHttp.Content.ReadFromJsonAsync<JsonElement>(timeout.Token);
        Assert.Equal(staleProblem.GetProperty("type").GetString(), stale.GetProperty("type").GetString());
        Assert.Equal(staleProblem.GetProperty("currentRevisionVersion").GetInt32(), stale.GetProperty("currentRevisionVersion").GetInt32());
        Assert.Equal(2, stale.GetProperty("currentRevisionVersion").GetInt32());

        edit["expectedRevisionVersion"] = 0;
        var invalid = ReadError(await mcp.CallToolAsync("update_knowledge", edit, cancellationToken: timeout.Token), "validation");
        using var invalidHttp = await http.PutAsJsonAsync(childPath, edit, timeout.Token);
        Assert.Equal(HttpStatusCode.BadRequest, invalidHttp.StatusCode);
        var validationProblem = await invalidHttp.Content.ReadFromJsonAsync<JsonElement>(timeout.Token);
        Assert.True(JsonElement.DeepEquals(validationProblem.GetProperty("errors"), invalid.GetProperty("errors")));
        Assert.True(JsonElement.DeepEquals(edited, await http.GetFromJsonAsync<JsonElement>(childPath, timeout.Token)));

        var referenceId = await VerifyDiscoveryAsync(mcp, http, parent, child, edited, timeout.Token);

        var statusPath = $"/api/workspaces/{LocalWorkspaceContext.PersonalWorkspaceId:D}/articles/{parentId:D}/status";
        using var archive = await http.PutAsJsonAsync(statusPath, new { status = "archived", expectedStructureVersion = 1 },
            timeout.Token);
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        ReadError(await mcp.CallToolAsync("get_knowledge", new Dictionary<string, object?> { ["id"] = childId },
            cancellationToken: timeout.Token), "article-not-found");
        edit["expectedRevisionVersion"] = 2;
        ReadError(await mcp.CallToolAsync("update_knowledge", edit, cancellationToken: timeout.Token), "article-not-found");
        ReadError(await mcp.CallToolAsync("create_knowledge", new Dictionary<string, object?>
        {
            ["title"] = "Hidden child",
            ["contentMarkdown"] = "",
            ["parentId"] = childId,
        }, cancellationToken: timeout.Token), "article-not-found");
        await VerifyArchivedDiscoveryAsync(mcp, http, childId, referenceId, timeout.Token);

        using var restore = await http.PutAsJsonAsync(statusPath, new { status = "active", expectedStructureVersion = 2 },
            timeout.Token);
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        var reopened = ReadSuccess(await mcp.CallToolAsync("get_knowledge", new Dictionary<string, object?> { ["id"] = childId },
            cancellationToken: timeout.Token));
        Assert.True(JsonElement.DeepEquals(edited, reopened));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        var revisions = await db.KnowledgeRevisions.AsNoTracking().Where(revision => revision.NodeId == childId)
            .OrderBy(revision => revision.Version).ToListAsync(timeout.Token);
        Assert.Collection(revisions,
            revision =>
            {
                Assert.Equal(originalRevisionId, revision.Id);
                Assert.Equal(initialMarkdown, revision.ContentMarkdown);
            },
            revision =>
            {
                Assert.Equal(Revision(edited).GetProperty("id").GetGuid(), revision.Id);
                Assert.Equal(editedMarkdown, revision.ContentMarkdown);
            });
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite, true)]
    [InlineData(PersistenceProvider.Sqlite, false)]
    [InlineData(PersistenceProvider.PostgreSql, true)]
    [InlineData(PersistenceProvider.PostgreSql, false)]
    [Trait("Category", "PostgreSql")]
    public async Task AuthorizesTheConfiguredWorkspaceAndRejectsCrossWorkspaceCalls(
        PersistenceProvider provider, bool workspaceIsOwned)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var selectedWorkspace = Guid.NewGuid();
        await using var factory = new LocalMcpFactory(workspaceId: selectedWorkspace, articleProvider: provider);
        using var http = factory.CreateClient();
        await factory.SeedPostgreSqlAsync(timeout.Token);
        var otherWorkspace = LocalWorkspaceContext.PersonalWorkspaceId;
        var otherPath = $"/api/workspaces/{otherWorkspace:D}/articles";
        using var creation = await http.PostAsJsonAsync(otherPath,
            new { title = "Other Article", contentMarkdown = "Private to the default workspace" }, timeout.Token);
        Assert.Equal(HttpStatusCode.Created, creation.StatusCode);
        var otherArticle = await creation.Content.ReadFromJsonAsync<JsonElement>(timeout.Token);
        var otherId = otherArticle.GetProperty("id").GetGuid();

        await using var mcp = await ConnectAsync(http, timeout.Token);
        var rootArgs = new Dictionary<string, object?> { ["title"] = "Selected workspace root", ["contentMarkdown"] = "", ["parentId"] = null };
        var missing = ReadError(await mcp.CallToolAsync("create_knowledge", rootArgs, cancellationToken: timeout.Token), "workspace-not-found");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            var ownerId = LocalWorkspaceContext.OwnerId;
            var now = DateTimeOffset.UtcNow;
            if (!workspaceIsOwned)
            {
                ownerId = Guid.NewGuid();
                db.Users.Add(new User(ownerId, "Other owner", now));
            }

            db.Workspaces.Add(new Workspace(selectedWorkspace, "Selected workspace", ownerId, now));
            db.Memberships.Add(new Membership(selectedWorkspace, ownerId, MembershipRole.Owner, now));
            await db.SaveChangesAsync(timeout.Token);
        }

        var inSelectedWorkspace = await mcp.CallToolAsync("create_knowledge", rootArgs, cancellationToken: timeout.Token);
        if (!workspaceIsOwned)
        {
            Assert.True(JsonElement.DeepEquals(missing, ReadError(inSelectedWorkspace, "workspace-not-found")));
            await VerifyDiscoveryWorkspaceDeniedAsync(mcp, otherId, timeout.Token);
            return;
        }

        var scopedRoot = ReadSuccess(inSelectedWorkspace);
        Assert.Equal(selectedWorkspace, scopedRoot.GetProperty("workspaceId").GetGuid());
        Assert.Equal(JsonValueKind.Null, scopedRoot.GetProperty("parentId").ValueKind);
        var selectedPath = $"/api/workspaces/{selectedWorkspace:D}/articles";
        Assert.True(JsonElement.DeepEquals(scopedRoot, await http.GetFromJsonAsync<JsonElement>(
            $"{selectedPath}/{scopedRoot.GetProperty("id").GetGuid():D}", timeout.Token)));

        var otherArgs = new Dictionary<string, object?> { ["id"] = otherId };
        ReadError(await mcp.CallToolAsync("get_knowledge", otherArgs, cancellationToken: timeout.Token), "article-not-found");
        otherArgs["workspaceId"] = otherWorkspace;
        ReadError(await mcp.CallToolAsync("get_knowledge", otherArgs, cancellationToken: timeout.Token), "validation");
        rootArgs["parentId"] = otherId;
        ReadError(await mcp.CallToolAsync("create_knowledge", rootArgs, cancellationToken: timeout.Token), "article-not-found");

        otherArgs.Remove("workspaceId");
        otherArgs["title"] = "Rejected edit";
        otherArgs["contentMarkdown"] = "";
        otherArgs["expectedRevisionVersion"] = 1;
        ReadError(await mcp.CallToolAsync("update_knowledge", otherArgs, cancellationToken: timeout.Token), "article-not-found");
        using var scopedRead = await http.GetAsync($"{selectedPath}/{otherId:D}", timeout.Token);
        Assert.Equal(HttpStatusCode.NotFound, scopedRead.StatusCode);
        Assert.True(JsonElement.DeepEquals(otherArticle, await http.GetFromJsonAsync<JsonElement>($"{otherPath}/{otherId:D}", timeout.Token)));

        var selectedId = scopedRoot.GetProperty("id").GetGuid();
        await VerifyDiscoveryWorkspaceIsolationAsync(mcp, selectedId, otherId, otherWorkspace, timeout.Token);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            var membership = await db.Memberships.SingleAsync(item => item.WorkspaceId == selectedWorkspace, timeout.Token);
            db.Entry(membership).Property(item => item.Role).CurrentValue = MembershipRole.Viewer;
            await db.SaveChangesAsync(timeout.Token);
        }

        await VerifyDiscoveryWorkspaceDeniedAsync(mcp, selectedId, timeout.Token);
    }

    [Fact]
    public async Task EndpointIsOptInAndRejectsUnexpectedHostAndBrowserOrigin()
    {
        await using (var disabled = new LocalMcpFactory(enabled: false))
        {
            using var http = disabled.CreateClient();
            using var missing = await http.PostAsync("/mcp", null);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        await using var factory = new LocalMcpFactory();
        using var client = factory.CreateClient();
        using var badHost = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Headers = { Host = "rebound.example" } };
        using var hostResponse = await client.SendAsync(badHost);
        Assert.Equal(HttpStatusCode.Forbidden, hostResponse.StatusCode);
        using var browser = new HttpRequestMessage(HttpMethod.Post, "/mcp");
        browser.Headers.Add("Origin", "https://example.test");
        using var browserResponse = await client.SendAsync(browser);
        Assert.Equal(HttpStatusCode.Forbidden, browserResponse.StatusCode);
    }

    [Fact]
    public async Task HostedProfileRefusesToEnableLocalMcp()
    {
        await using var factory = new LocalMcpFactory(provider: "PostgreSql");
        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("Local MCP requires the SQLite persistence profile.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EndpointRejectsNonLoopbackPeerEvenWithLocalHostHeader()
    {
        await using var factory = new LocalMcpFactory(remoteAddress: IPAddress.Parse("192.0.2.1"));
        using var http = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Headers = { Host = "localhost" } };
        request.Headers.Add("X-Forwarded-For", "127.0.0.1");
        using var response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static Task<McpClient> ConnectAsync(HttpClient http, CancellationToken cancellationToken) =>
        McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        }, http, ownsHttpClient: false), cancellationToken: cancellationToken);

    private static void AssertSchema(McpClientTool tool, string[] properties, string[] required, string[] output)
    {
        var schema = tool.JsonSchema;
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(properties, schema.GetProperty("properties").EnumerateObject().Select(property => property.Name).Order());
        Assert.Equal(required, schema.GetProperty("required").EnumerateArray().Select(property => property.GetString()).Order());
        Assert.Equal(output,
            tool.ProtocolTool.OutputSchema!.Value.GetProperty("properties").EnumerateObject().Select(property => property.Name).Order());
    }

    private static JsonElement ReadSuccess(CallToolResult result)
    {
        Assert.NotEqual(true, result.IsError);
        return ReadPayload(result);
    }

    private static JsonElement ReadError(CallToolResult result, string problem)
    {
        Assert.True(result.IsError);
        var payload = ReadPayload(result);
        Assert.Equal($"urn:knowledge:problem:{problem}", payload.GetProperty("type").GetString());
        return payload;
    }

    private static JsonElement ReadPayload(CallToolResult result)
    {
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
        using var document = JsonDocument.Parse(text.Text);
        Assert.True(result.StructuredContent.HasValue);
        var payload = result.StructuredContent.Value;
        Assert.True(JsonElement.DeepEquals(payload, document.RootElement));
        return payload;
    }

    private static JsonElement Revision(JsonElement article) => article.GetProperty("currentRevision");

    private sealed class LocalMcpFactory : WebApplicationFactory<Program>
    {
        private readonly string directory = Directory.CreateTempSubdirectory("knowledge-mcp-").FullName;
        private readonly bool enabled;
        private readonly Guid? workspaceId;
        private readonly string provider;
        private readonly IPAddress? remoteAddress;
        private readonly PersistenceProvider articleProvider;

        public LocalMcpFactory(
            bool enabled = true,
            Guid? workspaceId = null,
            string provider = "Sqlite",
            IPAddress? remoteAddress = null,
            PersistenceProvider articleProvider = PersistenceProvider.Sqlite)
        {
            this.enabled = enabled;
            this.workspaceId = workspaceId;
            this.provider = provider;
            this.remoteAddress = remoteAddress;
            this.articleProvider = articleProvider;
            UseKestrel(0);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Persistence:Provider", provider);
            builder.UseSetting("Persistence:SqliteConnectionString", $"Data Source={Path.Combine(directory, "knowledge.db")}");
            builder.UseSetting("LocalMcp:Enabled", enabled.ToString());
            if (workspaceId is Guid id)
            {
                builder.UseSetting("LocalMcp:WorkspaceId", id.ToString("D"));
            }

            if (articleProvider == PersistenceProvider.PostgreSql)
            {
                var connection = Environment.GetEnvironmentVariable("KNOWLEDGE_TEST_POSTGRES");
                Assert.False(string.IsNullOrWhiteSpace(connection), "scripts/verify.sh --integration configures PostgreSQL.");
                builder.UseSetting("Persistence:PostgreSqlConnectionString", connection);
                // Exercise both adapters against PostgreSQL without enabling MCP on a production PostgreSQL host.
                builder.ConfigureServices(services => services.AddScoped<KnowledgeDbContext>(
                    services => services.GetRequiredService<PostgreSqlKnowledgeDbContext>()));
            }

            if (remoteAddress is not null)
            {
                builder.ConfigureServices(services =>
                    services.AddSingleton<IStartupFilter>(new RemoteAddressFilter(remoteAddress)));
            }
        }

        public async Task SeedPostgreSqlAsync(CancellationToken cancellationToken)
        {
            if (articleProvider != PersistenceProvider.PostgreSql)
            {
                return;
            }

            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            Assert.True(db.Database.IsNpgsql());
            await db.Database.EnsureDeletedAsync(cancellationToken);
            await db.Database.MigrateAsync(cancellationToken);
            var now = DateTimeOffset.UtcNow;
            var ownerId = LocalWorkspaceContext.OwnerId;
            var workspace = LocalWorkspaceContext.PersonalWorkspaceId;
            db.AddRange(new User(ownerId, "Local test owner", now),
                new Workspace(workspace, "Local test workspace", ownerId, now),
                new Membership(workspace, ownerId, MembershipRole.Owner, now));
            await db.SaveChangesAsync(cancellationToken);
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            Directory.Delete(directory, recursive: true);
            GC.SuppressFinalize(this);
        }
    }

    private sealed class RemoteAddressFilter(IPAddress address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext context, RequestDelegate nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = address;
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
