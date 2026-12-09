using Knowledge.Server.Knowledge.Domain;
using Knowledge.Server.Workspaces.Domain;

namespace Knowledge.Server.Workspaces.Features;

internal static class WorkspaceImportValidation
{
    public static WorkspaceImportError? Validate(WorkspaceExportDocument document, bool disallowNul)
    {
        if (document.FormatVersion != WorkspaceExportDocument.CurrentFormatVersion)
        {
            return new("formatVersion", "Workspace import supports format version 1.");
        }

        if (!ValidName(document.Workspace.Name, Workspace.MaxNameLength, disallowNul))
        {
            return new("workspace.name", "The source workspace name is invalid.");
        }

        if (document.Articles.Any(article => article is null) || document.Revisions.Any(revision => revision is null) ||
            document.StructureChanges.Any(change => change is null) || document.Relations.Any(relation => relation is null))
        {
            return new("document", "Workspace document arrays must contain records.");
        }

        var articles = new Dictionary<Guid, WorkspaceExportArticle>();
        foreach (var article in document.Articles)
        {
            if (!articles.TryAdd(article.Id, article))
            {
                return new("articles", "Article IDs must be unique.");
            }

            if (article.StructureVersion < 1 || article.Status is not ("active" or "archived"))
            {
                return new("articles", "Articles require a positive structure version and a valid status.");
            }
        }

        if (!ValidHierarchy(articles, article => article.ParentId) ||
            !ValidHierarchy(articles, article => article.InitialParentId))
        {
            return new("articles", "Current and initial parents must form acyclic hierarchies within the document.");
        }

        return ValidateRevisions(document, articles, disallowNul) ??
            ValidateStructureChanges(document, articles) ?? ValidateRelations(document, articles);
    }

    private static WorkspaceImportError? ValidateRevisions(
        WorkspaceExportDocument document, Dictionary<Guid, WorkspaceExportArticle> articles, bool disallowNul)
    {
        var revisionIds = new HashSet<Guid>();
        foreach (var revision in document.Revisions)
        {
            if (!revisionIds.Add(revision.Id) || !articles.ContainsKey(revision.NodeId))
            {
                return new("revisions", "Revision IDs must be unique and each revision must belong to an Article in the document.");
            }

            if (!ValidName(revision.Title, KnowledgeRevision.MaxTitleLength, disallowNul) ||
                (disallowNul && revision.ContentMarkdown.Contains('\0')))
            {
                return new("revisions", "Revision titles and Markdown must be valid text for the destination.");
            }
        }

        var ordered = document with
        {
            Articles = document.Articles.OrderBy(article => article.Id).ToArray(),
            Revisions = document.Revisions.OrderBy(revision => revision.NodeId).ThenBy(revision => revision.Version).ToArray(),
        };
        return ordered.FindArticleWithInvalidRevisionSequence() is null
            ? null
            : new("revisions", "Each Article's revisions must start at version 1, advance by one, and end at its current revision.");
    }

    private static WorkspaceImportError? ValidateStructureChanges(
        WorkspaceExportDocument document, Dictionary<Guid, WorkspaceExportArticle> articles)
    {
        var changesByArticle = document.StructureChanges.ToLookup(change => change.NodeId);
        if (changesByArticle.Any(history => !articles.ContainsKey(history.Key)))
        {
            return new("structureChanges", "Each structure change must belong to an Article in the document.");
        }

        foreach (var article in document.Articles)
        {
            var parentId = article.InitialParentId;
            var version = 1;
            var status = "active";
            foreach (var change in changesByArticle[article.Id].OrderBy(change => change.Version))
            {
                var validOperation = change.Operation switch
                {
                    "move" => status == "active" && change.PreviousStatus is null && change.Status is null &&
                        change.PreviousParentId == parentId && change.ParentId != parentId &&
                        change.ParentId != article.Id && MatchesArticle(change.ParentId, articles),
                    "archive" => ValidStatusChange(change, status, "active", "archived"),
                    "restore" => ValidStatusChange(change, status, "archived", "active"),
                    _ => false,
                };
                if (!validOperation || change.Version < 2 || change.PreviousVersion != version || change.Version - 1 != version)
                {
                    return new("structureChanges", "Structure history must record consecutive changes and move only active Articles.");
                }

                version = change.Version;
                if (change.Operation == "move")
                {
                    parentId = change.ParentId;
                }
                else
                {
                    status = change.Status!;
                }
            }

            if (version != article.StructureVersion || parentId != article.ParentId || status != article.Status)
            {
                return new("structureChanges", "Structure history must reproduce each Article's current parent, status, and version.");
            }
        }

        return null;
    }

    private static bool ValidStatusChange(WorkspaceExportStructureChange change, string current, string from, string to) =>
        current == from && change.PreviousStatus == from && change.Status == to &&
        change.PreviousParentId is null && change.ParentId is null;

    private static WorkspaceImportError? ValidateRelations(
        WorkspaceExportDocument document, Dictionary<Guid, WorkspaceExportArticle> articles)
    {
        var relationIds = new HashSet<Guid>();
        var liveEdges = new HashSet<(string Type, Guid Source, Guid Target)>();
        foreach (var relation in document.Relations)
        {
            if (!relationIds.Add(relation.Id) || !articles.ContainsKey(relation.SourceId) ||
                !articles.ContainsKey(relation.TargetId) || relation.SourceId == relation.TargetId)
            {
                return new("relations", "Relation IDs must be unique and endpoints must be distinct Articles in the document.");
            }

            if (!KnowledgeRelation.IsSupported(relation.Type) ||
                KnowledgeRelation.OrderEndpoints(relation.Type, relation.SourceId, relation.TargetId).Source != relation.SourceId ||
                (relation.RemovedAt is null) != (relation.RemovedBy is null))
            {
                return new("relations", "Relations require a supported type, canonical endpoints, and paired removal fields.");
            }

            if (relation.RemovedAt is null && !liveEdges.Add((relation.Type, relation.SourceId, relation.TargetId)))
            {
                return new("relations", "Live relations must be unique for each type and ordered pair of endpoints.");
            }
        }

        var directedGraphs = liveEdges.Where(edge => edge.Type != KnowledgeRelation.RelatesTo).ToLookup(edge => edge.Type);
        foreach (var graph in directedGraphs)
        {
            if (HasCycle(articles.Keys, graph.Select(edge => (edge.Source, edge.Target))))
            {
                return new("relations", "Live directed relations must be acyclic within each type.");
            }
        }

        return null;
    }

    private static bool ValidName(string text, int limit, bool disallowNul) =>
        text.Length > 0 && text.Length <= limit && text == text.Trim() && (!disallowNul || !text.Contains('\0'));

    private static bool MatchesArticle(Guid? id, Dictionary<Guid, WorkspaceExportArticle> articles) =>
        id is null || articles.ContainsKey(id.Value);

    private static bool ValidHierarchy(Dictionary<Guid, WorkspaceExportArticle> articles,
        Func<WorkspaceExportArticle, Guid?> parentId)
    {
        var edges = new List<(Guid From, Guid To)>();
        foreach (var article in articles.Values)
        {
            if (parentId(article) is Guid parent)
            {
                if (!articles.ContainsKey(parent))
                {
                    return false;
                }

                edges.Add((parent, article.Id));
            }
        }

        return !HasCycle(articles.Keys, edges);
    }

    private static bool HasCycle(IEnumerable<Guid> nodes, IEnumerable<(Guid From, Guid To)> edges)
    {
        var incoming = nodes.ToDictionary(id => id, _ => 0);
        var outgoing = edges.ToLookup(edge => edge.From, edge => edge.To);
        foreach (var targets in outgoing)
        {
            foreach (var target in targets)
            {
                incoming[target]++;
            }
        }

        var ready = new Queue<Guid>(incoming.Where(degree => degree.Value == 0).Select(degree => degree.Key));
        var visited = 0;
        while (ready.TryDequeue(out var node))
        {
            visited++;
            foreach (var target in outgoing[node])
            {
                if (--incoming[target] == 0)
                {
                    ready.Enqueue(target);
                }
            }
        }

        return visited != incoming.Count;
    }
}
