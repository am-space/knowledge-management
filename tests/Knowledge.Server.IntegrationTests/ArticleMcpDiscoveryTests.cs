using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Server.Workspaces.Infrastructure;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Knowledge.Server.IntegrationTests;

public sealed partial class ArticleMcpTests
{
    private static void AssertToolSchemas(IList<McpClientTool> tools)
    {
        var names = tools.ToDictionary(tool => tool.Name);
        Assert.Equal(["create_knowledge", "get_context", "get_history", "get_knowledge", "get_related_knowledge",
            "link_knowledge", "search_knowledge", "update_knowledge"], names.Keys.Order());

        string[] article = ["createdAt", "createdBy", "currentRevision", "id", "parentId", "status",
            "structureVersion", "type", "workspaceId"];
        string[] page = ["items", "nextCursor"];
        AssertSchema(names["create_knowledge"], ["contentMarkdown", "parentId", "title"], ["contentMarkdown", "title"], article);
        AssertSchema(names["get_knowledge"], ["id"], ["id"], article);
        AssertSchema(names["update_knowledge"], ["contentMarkdown", "expectedRevisionVersion", "id", "title"],
            ["contentMarkdown", "expectedRevisionVersion", "id", "title"], article);
        AssertSchema(names["search_knowledge"], ["cursor", "pageSize", "q"], ["q"], page);
        AssertSchema(names["get_context"], ["id"], ["id"], ["ancestors", "article", "hasMoreAncestors"]);
        AssertSchema(names["link_knowledge"], ["id", "targetId", "type"], ["id", "targetId", "type"],
            ["createdAt", "createdBy", "direction", "id", "sourceId", "targetId", "type", "workspaceId"]);
        AssertSchema(names["get_related_knowledge"], ["cursor", "id", "pageSize"], ["id"], ["items", "nextCursor", "relatedArticles"]);
        AssertSchema(names["get_history"], ["cursor", "id", "pageSize"], ["id"], page);
        Assert.All(tools, tool => Assert.False(tool.ProtocolTool.Annotations?.OpenWorldHint));
        Assert.All(new[] { "get_knowledge", "search_knowledge", "get_context", "get_related_knowledge", "get_history" },
            name => Assert.True(names[name].ProtocolTool.Annotations?.ReadOnlyHint));
        var link = names["link_knowledge"].ProtocolTool.Annotations;
        Assert.NotEqual(true, link?.ReadOnlyHint);
        Assert.NotEqual(true, link?.IdempotentHint);
    }

    private static async Task<Guid> VerifyDiscoveryAsync(
        McpClient mcp, HttpClient http, JsonElement parent, JsonElement original, JsonElement edited,
        CancellationToken cancellationToken)
    {
        var articles = $"/api/workspaces/{LocalWorkspaceContext.PersonalWorkspaceId:D}/articles";
        var parentId = parent.GetProperty("id").GetGuid();
        var childId = edited.GetProperty("id").GetGuid();
        var childPath = $"{articles}/{childId:D}";
        using var referenceResponse = await http.PostAsJsonAsync(articles,
            new { title = "Markdown reference", contentMarkdown = "" }, cancellationToken);
        Assert.Equal(HttpStatusCode.Created, referenceResponse.StatusCode);
        var reference = await referenceResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        var referenceId = reference.GetProperty("id").GetGuid();

        var titlePage = await MatchAsync($"{articles}/search?q=Markdown&pageSize=1", "search_knowledge",
            ("q", "Markdown"), ("pageSize", 1));
        Assert.Equal(referenceId, Assert.Single(titlePage.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var searchCursor = ReadCursor(titlePage);
        var markdownPage = await MatchAsync($"{articles}/search?q=Markdown&pageSize=1&cursor={searchCursor}", "search_knowledge",
            ("q", "Markdown"), ("pageSize", 1), ("cursor", searchCursor));
        var hit = Assert.Single(markdownPage.GetProperty("items").EnumerateArray());
        Assert.Equal(childId, hit.GetProperty("id").GetGuid());
        Assert.Equal(Revision(edited).GetProperty("id").GetGuid(), hit.GetProperty("revisionId").GetGuid());
        Assert.Equal(2, hit.GetProperty("revisionVersion").GetInt32());
        Assert.Contains("Markdown", hit.GetProperty("excerpt").GetString(), StringComparison.Ordinal);
        Assert.Equal(JsonValueKind.Null, markdownPage.GetProperty("nextCursor").ValueKind);
        await ExpectProblemAsync(await CallAsync("search_knowledge", ("q", "other"), ("pageSize", 1), ("cursor", searchCursor)),
            await http.GetAsync($"{articles}/search?q=other&pageSize=1&cursor={searchCursor}", cancellationToken),
            HttpStatusCode.BadRequest, "validation", cancellationToken);

        var context = await MatchAsync($"{childPath}/context", "get_context", ("id", childId));
        Assert.Equal(childId, context.GetProperty("article").GetProperty("id").GetGuid());
        var ancestor = Assert.Single(context.GetProperty("ancestors").EnumerateArray());
        Assert.Equal(parentId, ancestor.GetProperty("id").GetGuid());
        Assert.Equal("Root", ancestor.GetProperty("title").GetString());
        Assert.False(context.GetProperty("hasMoreAncestors").GetBoolean());
        var rootContext = await MatchAsync($"{articles}/{parentId:D}/context", "get_context", ("id", parentId));
        Assert.Empty(rootContext.GetProperty("ancestors").EnumerateArray());

        var link = ReadSuccess(await CallAsync("link_knowledge",
            ("id", childId), ("targetId", referenceId), ("type", "depends_on")));
        Assert.Equal(childId, link.GetProperty("sourceId").GetGuid());
        Assert.Equal(referenceId, link.GetProperty("targetId").GetGuid());
        Assert.Equal("depends_on", link.GetProperty("type").GetString());
        Assert.Equal("outgoing", link.GetProperty("direction").GetString());
        Assert.Equal(LocalWorkspaceContext.OwnerId, link.GetProperty("createdBy").GetGuid());
        var incoming = await MatchAsync($"{articles}/{referenceId:D}/relations", "get_related_knowledge", ("id", referenceId));
        var incomingLink = Assert.Single(incoming.GetProperty("items").EnumerateArray());
        Assert.Equal(link.GetProperty("id").GetGuid(), incomingLink.GetProperty("id").GetGuid());
        Assert.Equal("incoming", incomingLink.GetProperty("direction").GetString());
        var neighbor = Assert.Single(incoming.GetProperty("relatedArticles").EnumerateArray());
        Assert.Equal(childId, neighbor.GetProperty("id").GetGuid());
        Assert.Equal(Revision(edited).GetProperty("title").GetString(), neighbor.GetProperty("title").GetString());

        using var symmetricResponse = await http.PostAsJsonAsync($"{childPath}/relations",
            new { targetId = parentId, type = "relates_to" }, cancellationToken);
        Assert.Equal(HttpStatusCode.Created, symmetricResponse.StatusCode);
        var symmetric = await symmetricResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        var firstLinks = await MatchAsync($"{childPath}/relations?pageSize=1", "get_related_knowledge", ("id", childId), ("pageSize", 1));
        var relationCursor = ReadCursor(firstLinks);
        var nextLinks = await MatchAsync($"{childPath}/relations?pageSize=1&cursor={relationCursor}", "get_related_knowledge",
            ("id", childId), ("pageSize", 1), ("cursor", relationCursor));
        var allLinks = firstLinks.GetProperty("items").EnumerateArray().Concat(nextLinks.GetProperty("items").EnumerateArray())
            .ToDictionary(item => item.GetProperty("type").GetString()!);
        Assert.Equal(2, allLinks.Count);
        Assert.True(JsonElement.DeepEquals(link, allLinks["depends_on"]));
        Assert.True(JsonElement.DeepEquals(symmetric, allLinks["relates_to"]));
        Assert.Equal("undirected", allLinks["relates_to"].GetProperty("direction").GetString());
        var neighbors = firstLinks.GetProperty("relatedArticles").EnumerateArray()
            .Concat(nextLinks.GetProperty("relatedArticles").EnumerateArray())
            .ToDictionary(item => item.GetProperty("id").GetGuid(), item => item.GetProperty("title").GetString());
        Assert.Equal(2, neighbors.Count);
        Assert.Equal("Root", neighbors[parentId]);
        Assert.Equal("Markdown reference", neighbors[referenceId]);
        Assert.Equal(JsonValueKind.Null, nextLinks.GetProperty("nextCursor").ValueKind);

        var history = await MatchAsync($"{childPath}/revisions?pageSize=1", "get_history", ("id", childId), ("pageSize", 1));
        Assert.True(JsonElement.DeepEquals(Revision(edited), Assert.Single(history.GetProperty("items").EnumerateArray())));
        var historyCursor = ReadCursor(history);
        var older = await MatchAsync($"{childPath}/revisions?pageSize=1&cursor={historyCursor}", "get_history",
            ("id", childId), ("pageSize", 1), ("cursor", historyCursor));
        Assert.True(JsonElement.DeepEquals(Revision(original), Assert.Single(older.GetProperty("items").EnumerateArray())));
        Assert.Equal(JsonValueKind.Null, older.GetProperty("nextCursor").ValueKind);

        var missing = Guid.NewGuid();
        foreach (var (tool, suffix) in new[] { ("get_context", "context"), ("get_related_knowledge", "relations"), ("get_history", "revisions") })
        {
            await ExpectProblemAsync(await CallAsync(tool, ("id", missing)),
                await http.GetAsync($"{articles}/{missing:D}/{suffix}", cancellationToken),
                HttpStatusCode.NotFound, "article-not-found", cancellationToken);
        }

        foreach (var (source, target, type, status, problem) in new[]
        {
            (childId, childId, "depends_on", HttpStatusCode.BadRequest, "validation"),
            (childId, parentId, "invalid", HttpStatusCode.BadRequest, "validation"),
            (childId, missing, "depends_on", HttpStatusCode.NotFound, "article-not-found"),
            (childId, referenceId, "depends_on", HttpStatusCode.Conflict, "relation-conflict"),
            (referenceId, childId, "depends_on", HttpStatusCode.Conflict, "relation-conflict"),
        })
        {
            await ExpectProblemAsync(await CallAsync("link_knowledge", ("id", source), ("targetId", target), ("type", type)),
                await http.PostAsJsonAsync($"{articles}/{source:D}/relations", new { targetId = target, type }, cancellationToken),
                status, problem, cancellationToken);
        }

        return referenceId;

        Task<CallToolResult> CallAsync(string tool, params (string Name, object? Value)[] arguments) =>
            CallAsyncWith(mcp, tool, cancellationToken, arguments);

        async Task<JsonElement> MatchAsync(string path, string tool, params (string Name, object? Value)[] arguments)
        {
            var actual = ReadSuccess(await CallAsync(tool, arguments));
            Assert.True(JsonElement.DeepEquals(await http.GetFromJsonAsync<JsonElement>(path, cancellationToken), actual));
            return actual;
        }
    }

    private static async Task VerifyArchivedDiscoveryAsync(
        McpClient mcp, HttpClient http, Guid hiddenId, Guid referenceId, CancellationToken cancellationToken)
    {
        var articles = $"/api/workspaces/{LocalWorkspaceContext.PersonalWorkspaceId:D}/articles";
        var search = ReadSuccess(await CallAsyncWith(mcp, "search_knowledge", cancellationToken, ("q", "Markdown")));
        Assert.True(JsonElement.DeepEquals(await http.GetFromJsonAsync<JsonElement>($"{articles}/search?q=Markdown", cancellationToken), search));
        Assert.Equal(referenceId, Assert.Single(search.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        foreach (var (tool, suffix) in new[] { ("get_context", "context"), ("get_related_knowledge", "relations"), ("get_history", "revisions") })
        {
            await ExpectProblemAsync(await CallAsyncWith(mcp, tool, cancellationToken, ("id", hiddenId)),
                await http.GetAsync($"{articles}/{hiddenId:D}/{suffix}", cancellationToken),
                HttpStatusCode.NotFound, "article-not-found", cancellationToken);
        }

        var atReference = $"{articles}/{referenceId:D}/relations";
        var visible = ReadSuccess(await CallAsyncWith(mcp, "get_related_knowledge", cancellationToken, ("id", referenceId)));
        Assert.True(JsonElement.DeepEquals(await http.GetFromJsonAsync<JsonElement>(atReference, cancellationToken), visible));
        Assert.Empty(visible.GetProperty("items").EnumerateArray());
        await ExpectProblemAsync(await CallAsyncWith(mcp, "link_knowledge", cancellationToken,
                ("id", referenceId), ("targetId", hiddenId), ("type", "supersedes")),
            await http.PostAsJsonAsync(atReference, new { targetId = hiddenId, type = "supersedes" }, cancellationToken),
            HttpStatusCode.Conflict, "article-archived", cancellationToken);
    }

    private static async Task VerifyDiscoveryWorkspaceIsolationAsync(
        McpClient mcp, Guid selectedId, Guid foreignId, Guid foreignWorkspace, CancellationToken cancellationToken)
    {
        var search = ReadSuccess(await CallAsyncWith(mcp, "search_knowledge", cancellationToken, ("q", "Private")));
        Assert.Empty(search.GetProperty("items").EnumerateArray());
        foreach (var tool in new[] { "get_context", "get_history", "get_related_knowledge" })
        {
            ReadError(await CallAsyncWith(mcp, tool, cancellationToken, ("id", foreignId)), "article-not-found");
            ReadError(await CallAsyncWith(mcp, tool, cancellationToken, ("id", foreignId), ("workspaceId", foreignWorkspace)),
                "validation");
        }

        ReadError(await CallAsyncWith(mcp, "search_knowledge", cancellationToken, ("q", "Private"), ("workspaceId", foreignWorkspace)),
            "validation");
        ReadError(await CallAsyncWith(mcp, "link_knowledge", cancellationToken,
            ("id", selectedId), ("targetId", foreignId), ("type", "relates_to")), "article-not-found");
        ReadError(await CallAsyncWith(mcp, "link_knowledge", cancellationToken,
            ("id", foreignId), ("targetId", selectedId), ("type", "relates_to")), "article-not-found");
        ReadError(await CallAsyncWith(mcp, "link_knowledge", cancellationToken,
            ("id", selectedId), ("targetId", foreignId), ("type", "relates_to"), ("workspaceId", foreignWorkspace)), "validation");
    }

    private static async Task VerifyDiscoveryWorkspaceDeniedAsync(McpClient mcp, Guid id, CancellationToken cancellationToken)
    {
        foreach (var tool in new[] { "get_context", "get_history", "get_related_knowledge" })
        {
            ReadError(await CallAsyncWith(mcp, tool, cancellationToken, ("id", id)), "workspace-not-found");
        }

        ReadError(await CallAsyncWith(mcp, "search_knowledge", cancellationToken, ("q", "Private")), "workspace-not-found");
        ReadError(await CallAsyncWith(mcp, "link_knowledge", cancellationToken,
            ("id", id), ("targetId", Guid.NewGuid()), ("type", "relates_to")), "workspace-not-found");
    }

    private static Task<CallToolResult> CallAsyncWith(
        McpClient mcp, string tool, CancellationToken cancellationToken, params (string Name, object? Value)[] arguments) =>
        mcp.CallToolAsync(tool, arguments.ToDictionary(argument => argument.Name, argument => argument.Value),
            cancellationToken: cancellationToken).AsTask();

    private static async Task ExpectProblemAsync(
        CallToolResult result, HttpResponseMessage response, HttpStatusCode status, string problem, CancellationToken cancellationToken)
    {
        using (response)
        {
            Assert.Equal(status, response.StatusCode);
            var expected = (await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken))!;
            expected.Remove("status");
            expected.Remove("traceId");
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(expected), ReadError(result, problem)));
        }
    }

    private static string ReadCursor(JsonElement page)
    {
        var cursor = page.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));
        return cursor;
    }
}
