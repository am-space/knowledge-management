using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Server.Infrastructure.Persistence;
using Knowledge.Server.Workspaces.Domain;
using Knowledge.Server.Workspaces.Features;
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
    public async Task WorkspaceImport_RoundTripsExportAndRemapsReferences(PersistenceProvider provider)
    {
        await using var factory = new ArticleApiFactory(provider: provider);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();
        var fixture = PortableDocument();
        var parent = fixture.Articles[0];
        var archived = fixture.Articles[1];
        var child = fixture.Articles[2];
        var sourceId = LocalWorkspaceContext.PersonalWorkspaceId;
        var sourcePath = $"/api/workspaces/{sourceId:D}";
        using var seed = await client.PostAsJsonAsync($"{sourcePath}/import", fixture);
        Assert.Equal(HttpStatusCode.OK, seed.StatusCode);
        Assert.Equal(new WorkspaceImportSummary(sourceId, 3, 4, 2, 3, 0, 0, 0),
            await seed.Content.ReadFromJsonAsync<WorkspaceImportSummary>());

        var source = await ReadExportAsync(client, sourceId);
        Assert.Equal(sourceId, source.Workspace.Id);
        Assert.Equal(fixture.Articles.Select(article => article.Id).Order(), source.Articles.Select(article => article.Id));
        Assert.Equal(fixture.Revisions.Select(revision => revision.Id).Order(), source.Revisions.Select(revision => revision.Id).Order());
        Assert.Equal(fixture.Relations.Select(relation => relation.Id).Order(), source.Relations.Select(relation => relation.Id));
        var sourceChild = Assert.Single(source.Articles, item => item.Id == child.Id);
        Assert.Equal(child with { CreatedBy = sourceChild.CreatedBy }, sourceChild);
        Assert.NotEqual(child.CreatedBy, sourceChild.CreatedBy);

        var destinationId = await CreateImportWorkspaceAsync(client, "Destination");
        var destinationPath = $"/api/workspaces/{destinationId:D}";
        using var import = await client.PostAsJsonAsync($"{destinationPath}/import", source);
        Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        Assert.Equal(new WorkspaceImportSummary(destinationId, 3, 4, 2, 3, 3, 4, 3),
            await import.Content.ReadFromJsonAsync<WorkspaceImportSummary>());
        using var repeat = await client.PostAsJsonAsync($"{destinationPath}/import", source);
        await AssertProblemAsync(repeat, HttpStatusCode.Conflict, "urn:knowledge:problem:workspace-import-destination-not-empty");

        var copy = await ReadExportAsync(client, destinationId);
        Assert.Equal("Destination", copy.Workspace.Name);
        Assert.Equal(LocalWorkspaceContext.OwnerId, copy.Workspace.CreatedBy);
        Assert.DoesNotContain(copy.Articles, item => source.Articles.Any(old => old.Id == item.Id));
        Assert.DoesNotContain(copy.Revisions, item => source.Revisions.Any(old => old.Id == item.Id));
        Assert.DoesNotContain(copy.Relations, item => source.Relations.Any(old => old.Id == item.Id));
        Guid CopiedArticleId(string title) => Assert.Single(copy.Revisions, item => item.Title == title).NodeId;
        var copiedParentId = CopiedArticleId("Initial parent");
        var copiedArchiveId = CopiedArticleId("Archive root");
        var copiedChildId = CopiedArticleId("Approved");
        var copiedChild = Assert.Single(copy.Articles, article => article.Id == copiedChildId);
        Assert.Equal(copiedParentId, copiedChild.InitialParentId);
        Assert.Equal(copiedArchiveId, copiedChild.ParentId);
        Assert.Equal("active", copiedChild.Status);
        Assert.Equal(2, copiedChild.StructureVersion);
        var copiedDraft = Assert.Single(copy.Revisions, revision => revision.Title == "Draft");
        var copiedCurrent = Assert.Single(copy.Revisions, revision => revision.Id == copiedChild.CurrentRevisionId);
        Assert.Equal(fixture.Revisions[2].ContentMarkdown, copiedDraft.ContentMarkdown);
        Assert.Equal(fixture.Revisions[3].ContentMarkdown, copiedCurrent.ContentMarkdown);
        Assert.Equal(2, copiedCurrent.Version);
        Assert.Equal(fixture.Revisions[3].CreatedAt, copiedCurrent.CreatedAt);
        Assert.Equal(copiedChild.CreatedBy, copiedDraft.CreatedBy);
        Assert.NotEqual(copiedChild.CreatedBy, copiedCurrent.CreatedBy);
        Assert.NotEqual(LocalWorkspaceContext.OwnerId, copiedCurrent.CreatedBy);
        Assert.NotEqual(sourceChild.CreatedBy, copiedChild.CreatedBy);

        var move = Assert.Single(copy.StructureChanges, change => change.Operation == "move");
        Assert.Equal((copiedChildId, copiedParentId, copiedArchiveId, copiedCurrent.CreatedBy),
            (move.NodeId, move.PreviousParentId!.Value, move.ParentId!.Value, move.ActorId));
        var exportedArchive = Assert.Single(copy.Articles, article => article.Id == copiedArchiveId);
        Assert.Equal("archived", exportedArchive.Status);
        var dependency = Assert.Single(copy.Relations, relation => relation.Type == "depends_on");
        Assert.Equal((copiedChildId, copiedParentId), (dependency.SourceId, dependency.TargetId));
        var removed = Assert.Single(copy.Relations, relation => relation.RemovedAt.HasValue);
        Assert.Equal(archived.CreatedAt.AddMinutes(2), removed.RemovedAt);
        Assert.Equal(copiedChild.CreatedBy, removed.RemovedBy);
        Assert.Equal(copiedCurrent.CreatedBy, removed.CreatedBy);
        var symmetric = Assert.Single(copy.Relations, relation => relation.Type == "relates_to" && relation.RemovedAt is null);
        Assert.Equal(new[] { copiedParentId, copiedArchiveId }.Order(), new[] { symmetric.SourceId, symmetric.TargetId });

        var destinationArticles = $"{destinationPath}/articles";
        using var hidden = await client.GetAsync($"{destinationArticles}/{copiedChildId:D}");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var restore = await client.PutAsJsonAsync($"{destinationArticles}/{copiedArchiveId:D}/status",
            new { status = "active", expectedStructureVersion = 2 });
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        using var read = await ReadJsonAsync(await client.GetAsync($"{destinationArticles}/{copiedChildId:D}"));
        Assert.Equal(copiedCurrent.Id, Id(CurrentRevision(read)));
        Assert.Equal(copiedCurrent.ContentMarkdown, CurrentRevision(read).GetProperty("contentMarkdown").GetString());
        using var history = await ReadJsonAsync(await client.GetAsync($"{destinationArticles}/{copiedChildId:D}/revisions"));
        Assert.Equal(new[] { copiedCurrent.Id, copiedDraft.Id }, history.RootElement.GetProperty("items").EnumerateArray().Select(Id));
        Assert.Equal(copiedCurrent.Id, Assert.Single(await SearchItemsAsync(client, destinationArticles, "quartz"))
            .GetProperty("revisionId").GetGuid());
        using var crossWorkspace = await client.GetAsync($"{destinationArticles}/{child.Id:D}");
        Assert.Equal(HttpStatusCode.NotFound, crossWorkspace.StatusCode);
        Assert.Equal(source.Articles, (await ReadExportAsync(client, sourceId)).Articles);
        Assert.NotEqual(parent.Id, copiedParentId);
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task WorkspaceImport_ValidatesDocumentAndAuthorizesDestination(PersistenceProvider provider)
    {
        await using var factory = new ArticleApiFactory(provider: provider);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();
        var fixture = PortableDocument();
        var workspaceId = LocalWorkspaceContext.PersonalWorkspaceId;
        var record = fixture.Articles[0];
        var archived = fixture.Articles[1];
        var link = fixture.Relations[0];
        var url = $"/api/workspaces/{workspaceId:D}/import";
        var foreignId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            var other = new User(Guid.NewGuid(), "Other", DateTimeOffset.UtcNow);
            db.AddRange(other, new Workspace(foreignId, "Foreign", other.Id, other.CreatedAt),
                new Membership(foreignId, other.Id, MembershipRole.Owner, other.CreatedAt),
                new Membership(foreignId, LocalWorkspaceContext.OwnerId, MembershipRole.Editor, other.CreatedAt));
            await db.SaveChangesAsync();
        }

        using var denied = await client.PostAsJsonAsync($"/api/workspaces/{foreignId:D}/import", fixture);
        await AssertProblemAsync(denied, HttpStatusCode.NotFound, "urn:knowledge:problem:workspace-not-found");

        foreach (var (bad, field) in new (WorkspaceExportDocument, string)[]
        {
            (fixture with { FormatVersion = 2 }, "formatVersion"),
            (fixture with { Articles = [.. fixture.Articles, record] }, "articles"),
            (fixture with { Articles = [record with { InitialParentId = fixture.Articles[2].Id }, .. fixture.Articles.Skip(1)] }, "articles"),
            (fixture with { Articles = [record with { ParentId = record.Id }, .. fixture.Articles.Skip(1)] }, "articles"),
            (fixture with { Revisions = [.. fixture.Revisions, fixture.Revisions[0]] }, "revisions"),
            (fixture with { Revisions = [fixture.Revisions[0] with { Version = 3 }, .. fixture.Revisions.Skip(1)] }, "revisions"),
            (fixture with { StructureChanges = [fixture.StructureChanges[0]] }, "structureChanges"),
            (fixture with
            {
                Articles = [record, archived with { ParentId = record.Id, StructureVersion = 3 }, fixture.Articles[2]],
                StructureChanges = [.. fixture.StructureChanges,
                    new(archived.Id, 2, 3, "move", null, record.Id, null, null, archived.CreatedAt.AddMinutes(4), archived.CreatedBy)],
            }, "structureChanges"),
            (fixture with { Relations = [link with { TargetId = foreignId }] }, "relations"),
            (fixture with { Relations = [link, link] }, "relations"),
            (fixture with { Relations = [link, link with { Id = Guid.NewGuid(), SourceId = link.TargetId, TargetId = link.SourceId }] }, "relations"),
            (fixture with { Relations = [link, link with { Id = Guid.NewGuid() }] }, "relations"),
        })
        {
            using var invalid = await client.PostAsJsonAsync(url, bad);
            using var problem = await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty(field, out _));
        }

        var wireOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var missingField = JsonSerializer.SerializeToNode(fixture, wireOptions)!.AsObject();
        Assert.True(missingField["articles"]![0]!.AsObject().Remove("parentId"));
        var invalidTime = JsonSerializer.SerializeToNode(fixture, wireOptions)!.AsObject();
        invalidTime["workspace"]!["createdAt"] = "2026-12-01T10:00:00+00:00";
        var invalidId = JsonSerializer.SerializeToNode(fixture, wireOptions)!.AsObject();
        invalidId["workspace"]!["id"] = "00000000-0000-0000-0000-000000000000";
        var nullRecord = JsonSerializer.SerializeToNode(fixture, wireOptions)!.AsObject();
        nullRecord["articles"]!.AsArray().Add((JsonNode?)null);
        foreach (var payload in new[]
        {
            "{}", "{", "{\"formatVersion\":1," + JsonSerializer.Serialize(fixture, wireOptions)[1..],
            missingField.ToJsonString(), invalidTime.ToJsonString(), invalidId.ToJsonString(), nullRecord.ToJsonString(),
        })
        {
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var invalid = await client.PostAsync(url, content);
            await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
        }

        if (provider == PersistenceProvider.PostgreSql)
        {
            var nulMarkdown = fixture with
            {
                Revisions = [fixture.Revisions[0] with { ContentMarkdown = "before\0after" }, .. fixture.Revisions.Skip(1)],
            };
            using var invalid = await client.PostAsJsonAsync(url, nulMarkdown);
            using var problem = await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, "urn:knowledge:problem:validation");
            Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("revisions", out _));
        }

        Assert.Empty((await ReadExportAsync(client, workspaceId)).Articles);
        var empty = fixture with { Articles = [], Revisions = [], StructureChanges = [], Relations = [] };
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var response = await client.PostAsJsonAsync(url, empty);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(new WorkspaceImportSummary(workspaceId, 0, 0, 0, 0, 0, 0, 0),
                await response.Content.ReadFromJsonAsync<WorkspaceImportSummary>());
        }
    }

    [Fact]
    public async Task WorkspaceImport_SqliteRestoresLargeRevisionHistoryWithCollisionsAcrossBatches()
    {
        await using var factory = new ArticleApiFactory();
        using var client = factory.CreateClient();
        var fixture = PortableDocument();
        var sourceId = LocalWorkspaceContext.PersonalWorkspaceId;
        using var source = await client.PostAsJsonAsync($"/api/workspaces/{sourceId:D}/import", fixture);
        Assert.Equal(HttpStatusCode.OK, source.StatusCode);

        const int revisionCount = 33_000;
        const string currentMarkdown = "# Imported current revision\r\n\r\n- Exact Markdown  \n";
        var template = fixture.Articles[0];
        var articleId = Guid.NewGuid();
        var revisions = Enumerable.Range(1, revisionCount)
            .Select(version => new WorkspaceExportRevision(Guid.NewGuid(), articleId, version, "Large history", "",
                template.CreatedAt, template.CreatedBy)).ToArray();
        revisions[0] = revisions[0] with { Id = fixture.Revisions[0].Id };
        revisions[^1] = revisions[^1] with { Id = fixture.Revisions[1].Id, ContentMarkdown = currentMarkdown };
        var document = fixture with
        {
            Articles = [template with { Id = articleId, CurrentRevisionId = revisions[^1].Id }],
            Revisions = revisions,
            StructureChanges = [],
            Relations = [],
        };

        var destinationId = await CreateImportWorkspaceAsync(client, "Large import");
        var path = $"/api/workspaces/{destinationId:D}";
        using var result = await client.PostAsJsonAsync($"{path}/import", document);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal(new WorkspaceImportSummary(destinationId, 1, revisionCount, 0, 0, 0, 2, 0),
            await result.Content.ReadFromJsonAsync<WorkspaceImportSummary>());

        using var read = await ReadJsonAsync(await client.GetAsync($"{path}/articles/{articleId:D}"));
        var current = CurrentRevision(read);
        Assert.Equal(articleId, Id(read.RootElement));
        Assert.Equal(revisionCount, current.GetProperty("version").GetInt32());
        Assert.Equal(currentMarkdown, current.GetProperty("contentMarkdown").GetString());
        Assert.NotEqual(revisions[^1].Id, Id(current));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        Assert.Equal(revisionCount, await db.KnowledgeRevisions.CountAsync(revision => revision.WorkspaceId == destinationId));
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task WorkspaceImport_ConcurrentImportsCoordinateEmptinessAndIds(PersistenceProvider provider)
    {
        await using var factory = new ArticleApiFactory(provider: provider);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();
        var fixture = PortableDocument();
        var firstId = LocalWorkspaceContext.PersonalWorkspaceId;
        var secondId = await CreateImportWorkspaceAsync(client, "Second");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var results = await Task.WhenAll(
            client.PostAsJsonAsync($"/api/workspaces/{firstId:D}/import", fixture, timeout.Token),
            client.PostAsJsonAsync($"/api/workspaces/{secondId:D}/import", fixture, timeout.Token));
        using var first = results[0];
        using var second = results[1];
        Assert.All(results, result => Assert.Equal(HttpStatusCode.OK, result.StatusCode));
        var summaries = await Task.WhenAll(results.Select(result => result.Content.ReadFromJsonAsync<WorkspaceImportSummary>(timeout.Token)));
        var unchanged = Assert.Single(summaries, summary => summary!.RemappedArticleCount == 0)!;
        var remapped = Assert.Single(summaries, summary => summary!.RemappedArticleCount == 3)!;
        Assert.Equal((0, 0), (unchanged.RemappedRevisionCount, unchanged.RemappedRelationCount));
        Assert.Equal((4, 3), (remapped.RemappedRevisionCount, remapped.RemappedRelationCount));

        var thirdId = await CreateImportWorkspaceAsync(client, "Third");
        var url = $"/api/workspaces/{thirdId:D}/import";
        var repeated = await Task.WhenAll(client.PostAsJsonAsync(url, fixture, timeout.Token),
            client.PostAsJsonAsync(url, fixture, timeout.Token));
        using var third = repeated[0];
        using var fourth = repeated[1];
        Assert.Single(repeated, response => response.StatusCode == HttpStatusCode.OK);
        using var problem = await AssertProblemAsync(Assert.Single(repeated, response => response.StatusCode == HttpStatusCode.Conflict),
            HttpStatusCode.Conflict, "urn:knowledge:problem:workspace-import-destination-not-empty");
        Assert.Equal(3, (await ReadExportAsync(client, thirdId)).Articles.Count);
    }

    [Theory]
    [InlineData(PersistenceProvider.Sqlite)]
    [InlineData(PersistenceProvider.PostgreSql)]
    [Trait("Category", "PostgreSql")]
    public async Task WorkspaceImport_FailedPointerWriteRollsBackAndCanBeRetried(PersistenceProvider provider)
    {
        await using var factory = new ArticleApiFactory(provider: provider);
        using var client = factory.CreateClient();
        await factory.SeedPostgreSqlAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        var userCount = await db.Users.CountAsync();
        await db.Database.ExecuteSqlRawAsync(provider == PersistenceProvider.Sqlite ? """
            CREATE TRIGGER RejectImportPointer BEFORE UPDATE OF "CurrentRevisionId" ON "KnowledgeNodes"
            BEGIN SELECT RAISE(ABORT, 'Private failure detail'); END;
            """ : """
            CREATE FUNCTION reject_import_pointer() RETURNS trigger AS $body$
            BEGIN RAISE EXCEPTION 'Private failure detail'; END;
            $body$ LANGUAGE plpgsql;
            CREATE TRIGGER reject_import_pointer BEFORE UPDATE OF "CurrentRevisionId" ON "KnowledgeNodes"
            FOR EACH ROW EXECUTE FUNCTION reject_import_pointer();
            """);

        var workspaceId = LocalWorkspaceContext.PersonalWorkspaceId;
        var fixture = PortableDocument();
        var url = $"/api/workspaces/{workspaceId:D}/import";
        using var failure = await client.PostAsJsonAsync(url, fixture);
        var error = await failure.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.InternalServerError, failure.StatusCode);
        Assert.DoesNotContain("Private failure detail", error, StringComparison.Ordinal);
        Assert.Equal(userCount, await db.Users.CountAsync());
        Assert.False(await db.KnowledgeNodes.AnyAsync());
        Assert.False(await db.KnowledgeRevisions.AnyAsync());
        Assert.False(await db.ArticleStructureChanges.AnyAsync());
        Assert.False(await db.KnowledgeRelations.AnyAsync());

        await db.Database.ExecuteSqlRawAsync(provider == PersistenceProvider.Sqlite
            ? "DROP TRIGGER RejectImportPointer" : "DROP TRIGGER reject_import_pointer ON \"KnowledgeNodes\"");
        using var retry = await client.PostAsJsonAsync(url, fixture);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(new WorkspaceImportSummary(workspaceId, 3, 4, 2, 3, 0, 0, 0),
            await retry.Content.ReadFromJsonAsync<WorkspaceImportSummary>());
    }

    private static WorkspaceExportDocument PortableDocument()
    {
        var date = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var owner = LocalWorkspaceContext.OwnerId;
        var author = Guid.NewGuid();
        var parent = new WorkspaceExportArticle(Guid.NewGuid(), null, null, Guid.NewGuid(), "active", 1, date, owner);
        var archived = new WorkspaceExportArticle(Guid.NewGuid(), null, null, Guid.NewGuid(), "archived", 2, date, owner);
        var child = new WorkspaceExportArticle(Guid.NewGuid(), archived.Id, parent.Id, Guid.NewGuid(), "active", 2, date, author);
        var (left, right) = parent.Id.CompareTo(archived.Id) < 0 ? (parent.Id, archived.Id) : (archived.Id, parent.Id);
        return new(1, new WorkspaceExportMetadata(Guid.NewGuid(), "Portable source", date, owner), [parent, archived, child],
        [
            new(parent.CurrentRevisionId, parent.Id, 1, "Initial parent", "", date, owner),
            new(archived.CurrentRevisionId, archived.Id, 1, "Archive root", "# Archived\n", date, owner),
            new(Guid.NewGuid(), child.Id, 1, "Draft", "# Café 🌲\r\n\tDraft  \r\n", date, author),
            new(child.CurrentRevisionId, child.Id, 2, "Approved", $"quartz\r\n[{parent.Id:D}](/articles/{parent.Id:D})  \n", date.AddMinutes(1), owner),
        ],
        [
            new(child.Id, 1, 2, "move", parent.Id, archived.Id, null, null, date.AddMinutes(1), owner),
            new(archived.Id, 1, 2, "archive", null, null, "active", "archived", date.AddMinutes(3), owner),
        ],
        [
            new(Guid.NewGuid(), child.Id, parent.Id, "depends_on", date.AddMinutes(2), owner, null, null),
            new(Guid.NewGuid(), left, right, "relates_to", date, owner, date.AddMinutes(2), author),
            new(Guid.NewGuid(), left, right, "relates_to", date.AddMinutes(2), owner, null, null),
        ]);
    }

    private static async Task<Guid> CreateImportWorkspaceAsync(HttpClient client, string name)
    {
        using var response = await client.PostAsJsonAsync("/api/workspaces", new { name });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var document = await ReadJsonAsync(response);
        return Id(document.RootElement);
    }

    private static async Task<WorkspaceExportDocument> ReadExportAsync(HttpClient client, Guid workspaceId) =>
        Assert.IsType<WorkspaceExportDocument>(await client.GetFromJsonAsync<WorkspaceExportDocument>(
            $"/api/workspaces/{workspaceId:D}/export"));
}
