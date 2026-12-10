# Workspace portability

## Download a workspace

In the web client, choose an owned workspace in **Active workspace**, then select **Download
workspace export**. The browser saves the server's attachment as `workspace-{workspaceId}.json`.
The button shows **Preparing workspace export…** while the browser receives and checks the JSON.
Switching workspaces cancels a pending export. The file contains saved workspace data, and any
unsaved Article draft stays in the editor.

If export fails, the web client shows the server's reason and leaves the download action available
to retry. An incomplete export also identifies the affected Article by its UUID.

### Download through HTTP

Call `GET /api/workspaces/{workspaceId}/export` with the lowercase, hyphenated UUID of a workspace
you own. Discover the ID with `GET /api/workspaces` or use the ID returned when creating the
workspace. For a local server listening on port 5080, set `workspace_id` to the chosen UUID and run
the following command.

```bash
curl --fail --show-error --output workspace.json \
  "http://localhost:5080/api/workspaces/$workspace_id/export"
```

The API returns `200 OK`, UTF-8 `application/json`, `Cache-Control: no-store`, and an attachment
filename of `workspace-{workspaceId}.json`. A malformed route ID returns HTTP `400` (`validation`).
An unknown workspace or one where the caller lacks an `Owner` membership returns HTTP `404`
(`workspace-not-found`). A missing trusted actor returns HTTP `403` (`workspace-access-denied`). See the
[HTTP problem detail contract](knowledge-contracts.md#http-routes) for the error representation.

The API returns HTTP `409` (`workspace-export-incomplete`) as Problem Details when an Article has
a missing current revision, an invalid revision sequence, or a hierarchy or structure history
reference to a node outside the export. The `articleId` property identifies the affected Article
and `detail` describes the problem.

The owner check, workspace metadata, and all content reads share one database snapshot. If an edit
commits during export, the current pointer and its revisions come from the same state. PostgreSQL
uses repeatable read and SQLite uses a deferred read transaction. The server materializes the
document before releasing the transaction and sending it. Memory use grows with the workspace.

Protect the file as you would the workspace itself. It includes archived Articles, superseded
revisions, and removed relations. Only the fields below are exported. User profiles, memberships,
credentials, settings, and derived search indexes are outside the format.

## Format version 1

The root JSON object has six required keys. `formatVersion` is the integer `1`. `workspace` is an
object and the remaining keys are arrays, including for an empty workspace. Fields listed as
nullable are present even when their value is `null`. IDs are nonzero lowercase, hyphenated UUIDs.
Timestamps are ISO 8601 UTC strings ending in `Z`. Numbers used for versions are positive
32-bit integers. Workspace names and revision titles are trimmed nonempty strings with limits of
200 and 500 UTF-16 code units, respectively. `contentMarkdown` is a JSON string containing the
exact stored text after JSON decoding. This includes mixed line endings, Unicode, trailing spaces,
and empty content.

| Key | Record fields | Array order |
| --- | --- | --- |
| `workspace` | `id`, `name`, `createdAt`, `createdBy` | Single source workspace |
| `articles` | `id`, nullable `parentId` and `initialParentId`, `currentRevisionId`, `status`, `structureVersion`, `createdAt`, `createdBy` | `id` ascending |
| `revisions` | `id`, `nodeId`, `version`, `title`, `contentMarkdown`, `createdAt`, `createdBy` | `nodeId`, then `version` ascending |
| `structureChanges` | `nodeId`, `previousVersion`, `version`, `operation`, nullable `previousParentId`, `parentId`, `previousStatus`, and `status`, plus `occurredAt` and `actorId` | `nodeId`, then `version` ascending |
| `relations` | `id`, `sourceId`, `targetId`, `type`, `createdAt`, `createdBy`, nullable `removedAt` and `removedBy` | `id` ascending |

Version 1 includes Article nodes. Every revision and structure change belongs to an included
Article. Version 1 omits a relation if either endpoint has an unsupported node type. This applies
to live and removed relations. An included Article's hierarchy and structure history must resolve
within the export so that import can reconstruct them.

UUID order follows ordinal order of their canonical string representations. Article parents point
to other Articles in the file. `null` identifies a root. `initialParentId`
preserves creation provenance and `parentId` holds the current hierarchy. `status` is `active` or
`archived` and describes the Article itself. Effective archive status is derived through the
current parent path. An Article's revisions start at version 1, advance by one, and end at
`currentRevisionId`. Revisions carry their owning Article's ID in `nodeId`.

The initial structure version is 1. Each audit record increments it by one. `move` records use
`previousParentId` and `parentId` and have both status fields set to `null`. `archive` and `restore`
records have both parent fields set to `null` and record their previous and new statuses. The
audit sequence starts from the initial parent and `active` status and ends at the Article's
current structure version, parent, and explicit status. Each `move` must occur while the Article
is explicitly `active` in that sequence.

Relations reference Article IDs in the same file. `depends_on` and `supersedes` point from
`sourceId` to `targetId`. `relates_to` is symmetric and stores the lower UUID in `sourceId`.
A relation is live when both removal fields are `null`. The file includes live relations with
archived endpoints and the separate records of previously removed relations.

## Import identity and conflict rules

1. Select an existing workspace you own. To import into a new workspace, create it first using the
   normal workspace API. The destination must contain zero Articles, including archived Articles.
   A nonempty destination returns a conflict. The destination's ID, name, and owner come from the
   destination. The source `workspace` object describes the file's origin.
2. Validate the entire document before writing. Require a supported format version, the documented
   record shapes, unique IDs within each record type, and valid in-file references. Reject cycles in
   the initial or current parent graph, inconsistent revision pointers or audit sequences,
   non-string Markdown or titles, and invalid live relation graphs. Apply the Article and relation
   invariants in the [knowledge contracts](knowledge-contracts.md#article-structure-and-relation-contracts).
   Reject text the destination provider cannot store, such as a NUL character in PostgreSQL text,
   with a validation error. Timestamp precision follows the destination provider, which can retain
   up to six fractional digits on PostgreSQL and seven on SQLite.
3. Keep each Article, revision, and relation UUID if it is available in its destination table.
   Generate a new UUID for any collision and consistently rewrite references using that record
   type's mapping. This includes parents, audit references, current-revision pointers, and both
   relation endpoints. Reorder symmetric endpoints after remapping. Markdown stays exact, including
   any links written as text. Use this identity policy for local portability. Hosted multi-user
   import requires its own identity and authorization review because preserving or remapping a
   caller-chosen UUID can reveal whether the ID already exists.
4. Treat source actor UUIDs as provenance. Map every distinct actor referenced by imported content
   to a fresh provenance-only user in the destination and reuse that mapping throughout the import.
   A matching UUID in the destination never connects source authorship to a destination account.
   Imported provenance grants no credentials, workspace memberships, or access.
5. Apply all records, pointers, and provenance inside one transaction. Recheck destination
   emptiness in the transaction and roll back every record on failure. A successful nonempty
   import makes a repeat into the same workspace conflict. A valid empty file is a repeatable
   no-op in an empty workspace. Importing the same file into another empty workspace creates an
   independent copy under the same collision rules.

## Import a workspace locally

Create an empty workspace, then send the export file to `POST /api/workspaces/{workspaceId}/import`.
Use the destination ID returned by workspace creation in the second command.

```bash
base_url=http://localhost:5080
curl --fail-with-body --show-error \
  --json '{"name":"Imported project"}' "$base_url/api/workspaces"

curl --fail-with-body --show-error \
  --json @workspace.json "$base_url/api/workspaces/$destination_id/import"
```

A successful request returns `200 OK` with `workspaceId`, `articleCount`, `revisionCount`,
`structureChangeCount`, and `relationCount`. The `remappedArticleCount`, `remappedRevisionCount`,
and `remappedRelationCount` fields count ID replacements. In a copy within one installation, the
source IDs are already in use. UUID links in Markdown still contain the original IDs after a remap.
Search indexes rebuild from the saved current revisions inside the import transaction.

The import expects JSON with the version 1 field names, types, and required fields, including
nullable fields. It rejects duplicate or unknown object properties. Request and memory limits from
the local HTTP host apply to the file.

| Response | Meaning and recovery |
| --- | --- |
| `400 validation` | The document or destination ID is invalid. The `errors` field identifies the affected collection or field. Correct the file or regenerate it and retry. |
| `403 workspace-access-denied` | The request requires a trusted local actor. |
| `404 workspace-not-found` | The requested workspace is unavailable to the caller. Select a workspace you own. |
| `409 workspace-import-destination-not-empty` | The destination contains at least one Article, including archived Articles. Create another empty workspace to import a new copy. |
| `500` | A persistence failure aborts the transaction. The response includes a trace ID for diagnosis. Once the failure is resolved, retry the same file against the same empty destination. |

After import, open the destination workspace to inspect visible Articles. Use the recovery API to
inspect archived branches and restore them when needed. A valid empty file remains a repeatable
no-op for an empty destination. Keep the original file until the imported content is verified.

## Worked example

`Plan` was created as a root, later moved under `Project`, and edited. `Project` is now explicitly
archived. The live dependency stays in the file, and `Plan` is visible in the ordinary API only
once its ancestor is restored.

```json
{
  "formatVersion": 1,
  "workspace": {
    "id": "00000000-0000-4000-8000-000000000401", "name": "Example workspace",
    "createdAt": "2026-12-01T10:00:00Z", "createdBy": "00000000-0000-4000-8000-000000000301"
  },
  "articles": [
    {
      "id": "00000000-0000-4000-8000-000000000001", "parentId": null, "initialParentId": null,
      "currentRevisionId": "00000000-0000-4000-8000-000000000101", "status": "archived", "structureVersion": 2,
      "createdAt": "2026-12-02T10:00:00Z", "createdBy": "00000000-0000-4000-8000-000000000301"
    },
    {
      "id": "00000000-0000-4000-8000-000000000002", "parentId": "00000000-0000-4000-8000-000000000001",
      "initialParentId": null, "currentRevisionId": "00000000-0000-4000-8000-000000000103",
      "status": "active", "structureVersion": 2,
      "createdAt": "2026-12-03T10:00:00Z", "createdBy": "00000000-0000-4000-8000-000000000302"
    }
  ],
  "revisions": [
    {
      "id": "00000000-0000-4000-8000-000000000101", "nodeId": "00000000-0000-4000-8000-000000000001",
      "version": 1, "title": "Project", "contentMarkdown": "# Project\n",
      "createdAt": "2026-12-02T10:00:00Z", "createdBy": "00000000-0000-4000-8000-000000000301"
    },
    {
      "id": "00000000-0000-4000-8000-000000000102", "nodeId": "00000000-0000-4000-8000-000000000002",
      "version": 1, "title": "Plan", "contentMarkdown": "Draft\r\n",
      "createdAt": "2026-12-03T10:00:00Z", "createdBy": "00000000-0000-4000-8000-000000000302"
    },
    {
      "id": "00000000-0000-4000-8000-000000000103", "nodeId": "00000000-0000-4000-8000-000000000002",
      "version": 2, "title": "Plan", "contentMarkdown": "Approved  \r\n",
      "createdAt": "2026-12-05T10:00:00Z", "createdBy": "00000000-0000-4000-8000-000000000301"
    }
  ],
  "structureChanges": [
    {
      "nodeId": "00000000-0000-4000-8000-000000000001", "previousVersion": 1, "version": 2,
      "operation": "archive", "previousParentId": null, "parentId": null,
      "previousStatus": "active", "status": "archived",
      "occurredAt": "2026-12-07T10:00:00Z", "actorId": "00000000-0000-4000-8000-000000000301"
    },
    {
      "nodeId": "00000000-0000-4000-8000-000000000002", "previousVersion": 1, "version": 2,
      "operation": "move", "previousParentId": null, "parentId": "00000000-0000-4000-8000-000000000001",
      "previousStatus": null, "status": null,
      "occurredAt": "2026-12-04T10:00:00Z", "actorId": "00000000-0000-4000-8000-000000000301"
    }
  ],
  "relations": [
    {
      "id": "00000000-0000-4000-8000-000000000201", "sourceId": "00000000-0000-4000-8000-000000000002",
      "targetId": "00000000-0000-4000-8000-000000000001", "type": "depends_on", "removedAt": null, "removedBy": null,
      "createdAt": "2026-12-06T10:00:00Z", "createdBy": "00000000-0000-4000-8000-000000000301"
    }
  ]
}
```

- **Free IDs.** Importing into a fresh store keeps the Article IDs ending in `001` and `002`, the
  three revision IDs, and the dependency ID. `Plan` still points to revision `103`. Its two
  trailing spaces and CRLF remain part of the Markdown.
- **Collision.** If `001` is already taken by an Article elsewhere in the destination store,
  the importer allocates a new ID for `Project`. It updates `Plan.parentId`, revision `101`'s
  `nodeId`, the archive record's `nodeId`, the move record's `parentId`, and dependency `201`'s `targetId`.
  Revision `101` keeps its own ID if available. The Article that already used `001` is untouched.
- **Repeat or failure.** Sending the complete file a second time to the same destination returns
  a nonempty-destination conflict. If the first attempt fails while saving the relation, the
  destination is still empty and the file can be retried after resolving the failure.
