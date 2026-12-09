# Knowledge application and HTTP contracts

This page defines the legacy Article API and the
[Milestone 2 API](#milestone-2-workspaces-and-navigation-contract) for personal workspaces,
owner-authorized selection, and scoped Article discovery and editing. The web client uses these
scoped routes for [workspace selection and Article navigation](frontend.md#workspace-selection-and-article-navigation).
The [local MCP contract](mcp.md) exposes the same Article create, read, and update use cases to agents.
The owner-authorized `GET /api/workspaces/{workspaceId}/export` route downloads the
[versioned workspace portability document](workspace-portability.md). The local
`POST /api/workspaces/{workspaceId}/import` route applies the document to an empty owned workspace.

## Trusted workspace context

Every knowledge operation receives an application-owned `WorkspaceContext` containing the active
workspace and actor identities. Presentation adapters resolve this context before invoking a
knowledge use case. Legacy Article routes and request bodies do not accept a workspace ID.

In local mode, startup idempotently provisions one configured local owner, that owner's membership,
and one personal workspace. The local host resolves legacy Article requests to that owner and
original workspace. A database ID, path, header, query parameter, route value, or request-body value
supplied by a client must not override that legacy scope. New workspace routes permit owner-authorized
workspace selection as described below. Hosted mode will replace this resolver with authenticated
principal and membership resolution without changing knowledge use cases or Article contracts.

Persistence queries and mutations still include the trusted workspace ID. When an Article ID does
not exist in that workspace, the operation returns `NotFound`; it does not reveal whether the same
ID exists elsewhere. Milestone 1 therefore exposes no distinct cross-workspace access response.

## Representations

Public JSON uses camel case and the following representations:

| Value | JSON representation |
| --- | --- |
| Node, revision, workspace, and actor IDs | UUID string in canonical lowercase hyphenated form |
| Timestamp | UTC RFC 3339 string with a `Z` suffix and sufficient precision to round-trip |
| Revision version | Positive JSON integer, starting at `1` and increasing by exactly one per node |
| Article type | The lowercase string `article` |
| Markdown | UTF-8 JSON string whose line endings and content round-trip without transformation |

An Article response represents stable node identity and its exact current immutable revision:

```json
{
  "id": "8a73e7fc-58e8-463b-9f3d-d2d641380adb",
  "type": "article",
  "createdAt": "2026-08-31T17:00:00Z",
  "createdBy": "50c68ff7-a599-4bf8-849b-775c84919f9a",
  "currentRevision": {
    "id": "c28bcfb5-0b81-4f69-9f88-206af7851184",
    "version": 1,
    "title": "First article",
    "contentMarkdown": "# First article\n",
    "createdAt": "2026-08-31T17:00:00Z",
    "createdBy": "50c68ff7-a599-4bf8-849b-775c84919f9a"
  }
}
```

`currentRevision.version` is the concurrency value. Clients retain it from a create or read result
and send it as `expectedRevisionVersion` when updating. Revision IDs identify exact content for
history and derived artifacts but are not the update token.

## Application operations

The Article application boundary has these inputs and results:

| Operation | Input | Success | Expected failures |
| --- | --- | --- | --- |
| Create | Trusted context, `title`, `contentMarkdown` | `Created` with the Article at revision 1 | `ValidationFailed` |
| Get | Trusted context, node ID | `Found` with the exact current Article revision | `NotFound` |
| Update | Trusted context, node ID, `expectedRevisionVersion`, `title`, `contentMarkdown` | `Updated` with the new exact current revision | `ValidationFailed`, `NotFound`, `RevisionConflict` |

These operations are implemented by the transport-independent `ArticleService`. Its result carries
one of the statuses above, an Article on success, field errors for validation failure, or the
current version for a revision conflict. HTTP and local MCP map that result and share the same
workspace, revision, and concurrency rules.

Titles and Markdown are required, non-null strings. Markdown may be empty. A title containing only whitespace is invalid, and a
title cannot exceed 500 characters after surrounding whitespace is removed. Unknown or unsupported
node types are not treated as Articles.

Create atomically inserts the node, revision 1, and current-revision pointer. Update performs the
following work in one database transaction:

1. Load the Article within the trusted workspace.
2. Compare its current revision version with `expectedRevisionVersion`.
3. Insert one immutable revision at the next version.
4. Move the node's current-revision pointer to that revision.

The version comparison must be enforced by a conditional database write or equivalent concurrency
check, not only by an earlier in-memory comparison. A stale version returns `RevisionConflict` and
creates no revision. Validation, not-found, cancellation, or persistence failure also leaves no
partial revision or pointer change. A successful update creates a revision even if its content is
identical; the operation records an accepted edit, while the UI may avoid submitting unchanged
content.

## HTTP routes

Milestone 1 exposes:

| Method and route | Request | Success |
| --- | --- | --- |
| `POST /api/articles` | `{ "title": string, "contentMarkdown": string }` | `201 Created`, Article body, and `Location: /api/articles/{id}` |
| `GET /api/articles/{id}` | None | `200 OK` with Article body |
| `PUT /api/articles/{id}` | `{ "expectedRevisionVersion": integer, "title": string, "contentMarkdown": string }` | `200 OK` with the updated Article body |

Create and update return the same Article representation as get. The API does not use `ETag` or
`If-Match` in Milestone 1. The local MCP tools use the same explicit version.

Failures use `application/problem+json` and RFC 9457 Problem Details. Each response includes
`type`, `title`, `status`, and `traceId`. Validation responses additionally include an `errors`
object keyed by camel case request field names. Problem `type` values are stable URNs:

| Application result or HTTP failure | Status | Problem `type` |
| --- | --- | --- |
| Malformed JSON, invalid route ID, or validation failure | `400` | `urn:knowledge:problem:validation` |
| Article absent from the trusted workspace | `404` | `urn:knowledge:problem:article-not-found` |
| Stale `expectedRevisionVersion` | `409` | `urn:knowledge:problem:revision-conflict` |
| Active workspace cannot be resolved from trusted context | `403` | `urn:knowledge:problem:workspace-access-denied` |

A revision-conflict response includes `currentRevisionVersion` so a client can explain the conflict
and offer a reload. It does not echo stored title or Markdown. A workspace access failure concerns
the trusted principal or host context itself; it is distinct from looking up a node outside that
context, which remains `404` to avoid cross-workspace disclosure.

Unexpected failures use a generic `500` Problem Details response without knowledge content,
credentials, database details, or exception text.

## Diagnostic allowlist

API error logs contain a fixed event message, request trace ID, and exception type name.
They omit exception objects, messages, stacks, request bodies, titles, and Markdown. EF Core
sensitive-data logging is disabled, and its save-failure and query-iteration-failure events are
suppressed because they include raw provider exceptions even when parameter logging is disabled.
SQL command diagnostics retain parameter placeholders; the API middleware supplies the safe
correlated error event. The generic `500` body contains only `type`, `title`, `status`, and `traceId`.
Other problem bodies add only the documented validation fields, current revision version, or
current structure version.

These guarantees cover the shipped Article and workspace request paths. Hosted authentication,
future request/body logging, and additional diagnostics require their own privacy review before
being enabled.

## Compatibility guidance

Article routes, methods, field names, representations, status codes, Problem Details types, and the
meaning of `expectedRevisionVersion` are public contracts. Clients must ignore unknown response and
Problem Details properties so the API can add metadata compatibly. Servers may add optional
properties, new routes, and new problem types without changing the Milestone 1 operations. Renaming
or removing fields, changing their types or meanings, or reusing an existing problem type for a
different condition requires explicit migration and compatibility guidance.

See [ADR-0004](adr/0004-explicit-revision-version-and-trusted-workspace-context.md) for the durable
decision behind these contracts.

## Milestone 2 workspaces and navigation contract

This contract resolves [issue #21](https://github.com/am-space/knowledge-management/issues/21).
[ADR-0005](adr/0005-authorized-workspace-routes-and-initial-hierarchy.md) extends the fixed local
workspace decision to authorized selection on new routes. Existing routes keep their default scope.
Workspace operations, selection authorization, and scoped Article routes are implemented.

### Trusted owner and request selection

The local host supplies the actor identity; HTTP never supplies an actor, owner, database path, or
connection string. Workspace operations use that trusted actor without requiring an active workspace.
An existing `Owner` membership authorizes access to a workspace. `CreatedBy` is provenance, not an
authorization substitute. Viewer/editor memberships confer no access through this personal-workspace
surface; sharing and role management remain deferred.

New Article routes contain `/api/workspaces/{workspaceId}/articles`. The route ID is an untrusted
selection request. Application authorization must verify the trusted actor's owner membership before
constructing the request's immutable `WorkspaceContext` or entering an Article use case. Every
knowledge query, parent lookup, and write then includes that authorized workspace ID. A non-HTTP
caller must pass through the same authorization boundary; transport parsing alone grants no access.

Selection is represented by each request's route, not by a server-side selected-workspace record,
mutable singleton, session, cookie, header, or query override. Two interleaved requests from the same
owner may select different owned workspaces safely. Browser preferences never become trusted context.
There is no `select` mutation endpoint. `GET /api/workspaces/{workspaceId}` validates a candidate
selection; every subsequent request independently authorizes it again.

The bootstrapped personal workspace retains its stable ID and is always the default for legacy
Article routes. Renaming it, creating another workspace, or changing a browser selection does not
change that default. A failed explicit selection never silently falls back to it. Without a trusted
actor the new surface returns `403` with `urn:knowledge:problem:workspace-access-denied`; PostgreSQL
hosted HTTP remains denied until authentication exists. Both providers can exercise these contracts
with trusted test-host identities.

### Workspace operations

Transport-independent workspace application behavior owns create/list/get/rename and ownership
authorization. HTTP maps its results to the responses below. Article listing and parent validation
likewise belong in shared Article application behavior, including pagination bounds for non-HTTP
callers; endpoints do not duplicate these rules.

A workspace representation has exactly these defined fields (the normal additive response rule
still applies):

```json
{
  "id": "616fa41a-20c4-4677-9af0-77f6d2e685ca",
  "name": "Personal",
  "createdAt": "2026-09-24T12:00:00Z",
  "createdBy": "50c68ff7-a599-4bf8-849b-775c84919f9a"
}
```

| Method and route | Input | Success |
| --- | --- | --- |
| `GET /api/workspaces` | Optional `pageSize`, `cursor` | `200` with `{ "items": Workspace[], "nextCursor": string or null, "defaultWorkspaceId": UUID }` |
| `POST /api/workspaces` | `{ "name": string }` | `201`, Workspace body, `Location: /api/workspaces/{id}` |
| `GET /api/workspaces/{workspaceId}` | None | `200`, Workspace body |
| `PUT /api/workspaces/{workspaceId}` | `{ "name": string }` | `200`, renamed Workspace body |

List returns only owned workspaces. `defaultWorkspaceId` identifies the authorized bootstrapped
workspace on every page, even when its item is on another page. If that default can no longer be
authorized, list returns the workspace-access-denied `403` instead of exposing an unauthorized ID
or choosing another default. This problem uses the title `Workspace access denied.` Explicit
owned-workspace operations do not depend on default selection.

`name` is a required non-null string, trimmed using the existing domain whitespace rules, with
1–200 UTF-16 code units after trimming. Duplicate names are allowed; IDs distinguish workspaces.
Creation generates a new ID and atomically inserts the workspace and the trusted actor's `Owner`
membership. The creation timestamp is truncated to microseconds before saving so create and later
reads report the same value on both providers. A failure or cancellation observed before transaction
commit leaves neither record; after commit, both records are durable even if the request is canceled
or its response is lost.
No input can assign a different owner.
Rename preserves ID, `CreatedAt`, `CreatedBy`, and memberships. An identical normalized name is a
successful no-op. Concurrent renames use the last committed name; workspace names are mutable labels
and do not create Article revisions or a workspace-name audit history in Milestone 2. Workspace
deletion, ownership transfer, and membership mutations are unavailable.

### Article routes and representations

| Method and route | Input | Success |
| --- | --- | --- |
| `GET /api/workspaces/{workspaceId}/articles` | Optional `parentId`, `pageSize`, `cursor` | `200`, Article summary page |
| `POST /api/workspaces/{workspaceId}/articles` | `{ "title": string, "contentMarkdown": string, "parentId"?: UUID or null }` | `201`, scoped Article body, `Location: /api/workspaces/{workspaceId}/articles/{id}` |
| `GET /api/workspaces/{workspaceId}/articles/{id}` | None | `200`, scoped Article body |
| `PUT /api/workspaces/{workspaceId}/articles/{id}` | Existing update body with `expectedRevisionVersion`, `title`, `contentMarkdown` | `200`, scoped Article body |

The scoped Article body contains every existing Article field plus `workspaceId` and `parentId`
(UUID or JSON null). The workspace ID is server-confirmed context, not an authorization token.
Create, get, and update use this same representation. Revision and exact Markdown semantics remain
unchanged. Scoped Article writes store UTC timestamps at microsecond precision, so the timestamp
returned on a write matches subsequent reads on either provider. A scoped update returns a
`parentId` validation error whenever the field is supplied, even if it is null or matches the
current parent.
Ordinary Article reads and content updates operate on effectively active Articles with a
committed current revision. See [archive and restore](#archive-and-restore) for visibility and
recovery.

See [Article revision history](#article-revision-history) for listing, reading, and restoring
immutable content.

Listing without `parentId` returns roots only. A canonical UUID selects that Article's direct
children, not all descendants. Empty, repeated, malformed, and literal `null` query values are
validation errors; root selection is expressed by omission. Parent existence and suitability are
checked in the authorized workspace before returning children, so an absent parent gives `404`,
while an existing parent with no children gives a successful empty page. For ancestors and
moves, use the [Article hierarchy routes](#move-and-hierarchy).

An Article summary page has this shape:

```json
{
  "items": [
    {
      "id": "8a73e7fc-58e8-463b-9f3d-d2d641380adb",
      "workspaceId": "616fa41a-20c4-4677-9af0-77f6d2e685ca",
      "parentId": null,
      "type": "article",
      "title": "First article",
      "createdAt": "2026-09-24T12:00:00Z",
      "currentRevisionId": "c28bcfb5-0b81-4f69-9f88-206af7851184",
      "currentRevisionVersion": 1,
      "hasChildren": false
    }
  ],
  "nextCursor": null
}
```

Summaries omit Markdown and author details. `title`, `currentRevisionId`, and
`currentRevisionVersion` describe one committed current revision of that node, never a mixture of
revisions. `hasChildren` considers only eligible direct children in the same workspace. The listed
nodes and selectable parents are effectively active Articles with a committed current revision.
Milestone 1 Articles start as active roots. Use the separate
[recovery routes](#archive-and-restore) to discover archived Articles.

### Ordering and bounded retrieval

Workspace and Article lists use the same pagination rules:

- Order by immutable `createdAt` ascending, then ID ascending. Equal timestamps compare UUIDs by
  their canonical lowercase hyphenated strings in ordinal order, identically on both providers.
  Workspace rename and Article title/revision edits do not move items between pages.
- `pageSize` is an integer from 1 through 100, default 50. Invalid or repeated values return `400`;
  the server does not silently clamp them. Each response has at most that many items. There is no
  total count. An empty list returns `items: []` and `nextCursor: null`.
- A non-null `nextCursor` means more items existed when the page was read. Pass it unchanged with
  the same workspace, parent selection, and page size. The continuation starts strictly after the
  last returned `(createdAt, id)`; it does not use offsets. The final page returns null.
- Cursors are opaque, versioned, URL-safe strings of at most 2048 characters. Their encoded state
  binds the operation, trusted actor, workspace/parent scope where applicable, page size, and last
  ordering key. They contain no titles, names, or Markdown. Encoding is not encryption and a cursor
  grants no authorization. Revalidate actor ownership and parent suitability on every page and
  always derive query scope from the authorized request, never from cursor state alone.
- Empty, repeated, oversized, malformed, unsupported-version, or scope/page-size-mismatched cursors
  return `400` with an `errors.cursor` entry after scope authorization. Tokens have no time expiry
  in this version; they remain valid across process restarts. Clients restart a list if rejected.
- Pages are live reads, not a snapshot across requests. With no mutations, following continuations
  visits every eligible item exactly once. A concurrent insertion before the last key requires a
  refresh to appear; one after it may appear on a later page. Current titles and child indicators
  can change. Refresh starts without a cursor, and the UI deduplicates merged results by node ID.

### Creation-time parent validation and provenance

Omitted or null `parentId` creates a root. A non-null value must be a canonical UUID identifying an
eligible, already committed Article in the authorized workspace. Missing, unsupported, inactive, or
cross-workspace parents produce the same Article-not-found response without echoing parent data.
Invalid UUID syntax is a `400` field error. The application checks suitability inside the creation
transaction; database constraints reinforce same-workspace parenting and prohibit self-parenting.

The server generates the new node ID. The domain also rejects `parentId == id`, including non-HTTP
construction, as a validation failure. Creation cannot introduce a hierarchy cycle: its only edge
points from a new node to an existing node. Integrity tests cover self-parenting and the
cross-workspace parent constraint on both providers.

Parent assignment, the node, revision 1, and the current-revision pointer commit atomically.
`ParentId` is immutable creation metadata in Milestone 2, attributed to the node's existing
`CreatedBy` and `CreatedAt`. Revision 1 records the content accepted in that same transaction.
This is the initial hierarchy provenance record; no synthetic content revision or separate move
event is created. All later content updates retain that parent. Historical content does not imply
a versioned hierarchy. Existing roots keep null parents and their original provenance; upgrade
does not invent events or rewrite revisions. [ADR-0008](adr/0008-article-structure-and-relation-audit.md)
extends provenance to moves, status transitions, and relations.

### New-route errors and response allowlist

All new routes use the existing Problem Details envelope and privacy rules. This table adds or
clarifies failures for the new surface; existing routes retain their current behavior.

| Condition | Status and problem type | Validation field, if applicable |
| --- | --- | --- |
| No trusted actor, including current hosted PostgreSQL HTTP | `403`, `urn:knowledge:problem:workspace-access-denied` | None |
| Well-formed workspace ID is missing or is not owned by actor | `404`, `urn:knowledge:problem:workspace-not-found` | None |
| Empty or malformed workspace or scoped Article write body | `400`, `urn:knowledge:problem:validation` | `request` |
| Malformed route or parent UUID | `400`, `urn:knowledge:problem:validation` | `workspaceId`, `id`, or `parentId` |
| Invalid name/content/version/list query or supplied scoped-update parent | `400`, `urn:knowledge:problem:validation` | `name`, `title`, `contentMarkdown`, `expectedRevisionVersion`, `parentId`, `pageSize`, or `cursor` |
| Article or selected parent absent/ineligible in authorized workspace | `404`, `urn:knowledge:problem:article-not-found` | None |
| Self-parenting attempted at application boundary | `400`, `urn:knowledge:problem:validation` | `parentId` |
| Stale content update | `409`, `urn:knowledge:problem:revision-conflict` | Existing `currentRevisionVersion` extension |

The workspace-not-found problem title is `Workspace not found.` It has no workspace name,
owner, membership, or selection details. Existing problem titles remain unchanged. Structurally
malformed requests can fail validation without a database lookup. For well-formed requests, check
trusted identity, authorize the requested workspace, then resolve the parent/Article or continuation.
Thus a missing workspace and another owner's workspace have indistinguishable responses, even when
an Article or cursor from elsewhere is also supplied. Never return a revision-conflict version from
outside the authorized workspace.

Workspace operations use the title `A trusted actor is required.` when the trusted actor is missing.
Existing legacy Article routes retain their current title and response contract.

## Workspace Article search

`GET /api/workspaces/{workspaceId}/articles/search?q=release+notes` searches the committed current
titles and Markdown bodies of active Articles anywhere in the authorized workspace. Each Article
must match all query terms across those two fields. Words and numbers are matched case-insensitively
using the database tokenizer. Combining marks stay attached to their word. Punctuation and
whitespace in the query separate terms. The providers can differ in how they recognize tokens in
stored text and how they select excerpt boundaries.
Quotes, operators, and wildcards have no search syntax. Search checks the Article's status and
ancestry before applying pagination. See [archive and restore](#archive-and-restore).

| Parameter | Rules |
| --- | --- |
| `q` | Required once, at most 200 UTF-16 code units, with at least one letter or number. |
| `pageSize` | Optional integer from 1 through 100, default 50. |
| `cursor` | Optional continuation from the previous page. Pass the same query and page size. |

Search ranks a title containing every term first and orders equal ranks by the canonical Article ID
in ascending ordinal order. Cursors bind the operation, actor, workspace, parsed terms, and page size.
Each page reauthorizes the workspace. Pages reflect live state and edits can change membership and
rank between requests. Refresh from the first page to see current results.

A successful page contains up to `pageSize` items. `nextCursor` is null on the last page, including
an empty match set. The response has this shape.

```json
{
  "items": [
    {
      "id": "8a73e7fc-58e8-463b-9f3d-d2d641380adb",
      "workspaceId": "616fa41a-20c4-4677-9af0-77f6d2e685ca",
      "title": "Deployment",
      "revisionId": "c28bcfb5-0b81-4f69-9f88-206af7851184",
      "revisionVersion": 1,
      "excerpt": "See the release notes for migration steps."
    }
  ],
  "nextCursor": null
}
```

The excerpt is title text for a full title match or a short fragment of the matching Markdown body,
up to 320 characters. Render it as text. It can contain source Markdown or HTML characters. The
title, excerpt, and revision identity come from the same commit.

Use an [exact revision read](#article-revision-history) with the returned `revisionId` to read the
matching content after a subsequent edit.

Both routes use the scoped workspace authorization rules above. Invalid or repeated search
parameters return the standard `400` Problem Details response with entries in `errors.q`,
`errors.pageSize`, or `errors.cursor`.

The web search surface and MCP `search_knowledge` share this page and its continuation. The MCP
host supplies the authorized workspace and returns validation failures in the local MCP error
envelope. [MCP tool schemas](mcp.md#tool-schemas)

Responses expose only the documented workspace, scoped Article, summary, page, and error fields.
Validation messages describe the rule without echoing names, content, or cursors. Extend the shipped
diagnostic allowlist to the new paths: no request bodies, workspace names, Markdown, raw provider
exceptions, or cursor values in application error logs. Cancellation/failure must leave no partial
workspace/membership or node/revision writes.

### Compatibility and delivery boundary

`POST`, `GET`, and `PUT /api/articles[/{id}]` retain their request shapes, response shapes, status
codes, Location values, and fixed default-workspace behavior. Legacy creates remain roots; these
routes do not gain parent or workspace selection. Their existing unknown-body-field handling remains
unchanged: such fields cannot select an owner/workspace or change a parent. A legacy read or content
update of a nested Article in the default workspace still works by ID and preserves its parent.
Existing clients need no migration. Scoped and legacy adapters delegate to the same Article behavior.

Milestone 2 clients use scoped routes consistently, including for the default workspace. They must
retain the full scoped Location or the `(workspaceId, id)` pair; a bare Article ID does not encode
selection. The server-backed list discovers existing Articles independently of browser storage.
The Article navigation migration replaces the parent index to support ordered listing. The
bootstrapped owner, workspace, memberships, node IDs, revisions, and current pointers survive the
upgrade unchanged. Both providers verify root discovery and legacy and scoped reads from an
upgraded Milestone 1 database. See [testing](testing.md#executable-evidence).

## Article revision history

These routes use the owner-authorized workspace and require an effectively active Article with a
committed current revision. All paths below start with
`/api/workspaces/{workspaceId}/articles/{id}`.

| Method and suffix | Input | Success |
| --- | --- | --- |
| `GET /revisions` | Optional `pageSize` (1–100, default 50) and `cursor` | `200`, page with `items` and `nextCursor` |
| `GET /revisions/{revisionId}` | Canonical revision UUID | `200`, exact revision object |
| `POST /revisions/{revisionId}/restore` | Canonical source revision UUID and `{ "expectedRevisionVersion": integer }` | `200`, scoped Article body with the newly appended `currentRevision` |

History items and exact reads use the same object as `currentRevision`, with `id`, `version`,
`title`, `contentMarkdown`, `createdAt`, and `createdBy`. Titles and Markdown are returned as
stored. Every revision retains its ID, timestamp, and author after an edit or restore.
The history includes the current revision and orders by descending version. Pass a non-null
`nextCursor` unchanged with the same workspace, Article, and page size to continue with versions
strictly older than the last item. New revisions appear when the client refreshes from the first
page. Cursors also bind the trusted actor and operation, and each page rechecks visibility. The
final page returns `nextCursor: null`.

Restore uses the current revision version observed by the caller as the positive
`expectedRevisionVersion`. The source is selected by its exact revision ID. Restore copies the
source title and Markdown into the next version with a new revision ID, the trusted restoring
actor, and the server's UTC timestamp. It appends even when the selected revision is already
current or the content is identical. The Article ID, structure version, parent, status, and all
earlier revisions are preserved. The append, pointer change, and current search projection commit
together under the same workspace write guard as an edit. A failed operation leaves the history
and current pointer as they were.

| Condition | Status and Problem Details type |
| --- | --- |
| Workspace unavailable to the actor | `404`, `urn:knowledge:problem:workspace-not-found` |
| Article missing, foreign, or effectively archived when listing or restoring | `404`, `urn:knowledge:problem:article-not-found` |
| No matching revision for an exact read, or no matching source within an eligible Article when restoring | `404`, `urn:knowledge:problem:revision-not-found` |
| Stale `expectedRevisionVersion` for an eligible Article and source revision | `409`, `urn:knowledge:problem:revision-conflict`, with `currentRevisionVersion` |
| Malformed ID, invalid or repeated paging input, mismatched cursor, or missing or nonpositive expected version | `400`, `urn:knowledge:problem:validation` |

Field validation uses `errors.id`, `errors.revisionId`, `errors.pageSize`, `errors.cursor`, or
`errors.expectedRevisionVersion`, as applicable.

The web comparison can pair exact revisions by ID and use the current Article version to guard a
restore. On conflict, refresh the current Article before offering a new restore attempt. A
successful restore returns the new current revision for the editor and history refresh. The
shared application service exposes `ListRevisionsAsync`, `GetRevisionAsync`, and
`RestoreRevisionAsync` for callers with trusted, authorized workspace context. MCP `get_history`
uses the same listing operation and revision objects. [MCP tool schemas](mcp.md#tool-schemas)

## Article structure and relation contracts

[ADR-0008](adr/0008-article-structure-and-relation-audit.md) defines the behavior for move,
archive/restore, and relation operations. The
[compatibility and acceptance matrix](testing.md#article-structure-and-relation-acceptance-matrix)
applies to SQLite and PostgreSQL. The workspace owner can use scoped HTTP to move Articles,
read ancestor context, archive and restore branches, and manage typed relations.

### Versions, provenance, and transaction boundaries

| Operation | Required precondition | Committed state |
| --- | --- | --- |
| Move, including a move to the root | `expectedStructureVersion` for the moved Article | New parent, structure version +1, one move audit record |
| Archive or restore status | `expectedStructureVersion` for the selected Article | New explicit status, structure version +1, one status audit record |
| Edit or restore content | `expectedRevisionVersion` for the selected Article | Next immutable revision and new current pointer |
| Create a relation | Both endpoints eligible, live edge absent, graph valid | New relation ID with actor and creation time |
| Remove a relation | Exact relation ID in scope, live endpoints eligible for a first removal | Write-once removal actor and time on that relation |

`structureVersion` is a positive integer beginning at 1 on existing and new Articles. Scoped
reads and successful move and status responses carry the current value with the committed
parent and explicit status. Content writes leave the structure version alone. Structural
writes leave every revision and the current pointer alone. The node's original parent, creator,
and creation time attribute version 1. Each later structural change records workspace, node,
trusted actor, server UTC time, operation, versions before and after, and the previous and
new parent or explicit status. Audit ordering within an Article uses the resulting structure
version. An ancestor's move or status change leaves descendants' own parent, status, and
versions intact.

Load and validate each resource under the trusted workspace. After authorization and input
validation, return the applicable scoped not-found result for missing, foreign, or unsupported
resources before returning state or version conflicts. With in-scope resources, compare the
expected structure version before checking eligibility or treating a request as a no-op. A stale
value returns `StructureConflict` (HTTP 409) with `currentStructureVersion` and no content.
An eligible same-parent move or already-satisfied status change with the current version succeeds
with unchanged state, version, and audit history. After a successful change, repeating the old
request returns a version conflict. Re-read state after a lost response before deciding to retry.

Validate ancestry, effective status, and live edges after acquiring a write guard and inside the
transaction that commits the change. Every write that can invalidate those checks participates,
including child creation, edits and content restores, moves, status transitions, and relation
mutations. PostgreSQL can lock the selected workspace row before reading dependent state. SQLite
can reserve its writer before reading that state. Another transaction must validate against the
committed winner after acquiring the guard. If a transaction is retried after a transient
concurrency failure, it repeats scoped reads and validation. Publish a successful result only
after commit. Rejection, rollback, or pre-commit cancellation leaves the live state, versions,
revisions, and audit records as they were.

### Move and hierarchy

The destination is an eligible same-workspace Article or null for a root. Both the moved Article
and a non-null destination must be effectively active. A self-parent request is a validation
error (HTTP 400). Moving beneath a descendant is a hierarchy conflict (409). Check the full
destination ancestry under the write guard. Moving an Article preserves its identity, content,
and the parent links of its descendants. Context and navigation use the committed live path.

| Scoped route | Input | Success |
| --- | --- | --- |
| `GET /api/workspaces/{workspaceId}/articles/{id}/context` | None | `200` with `article`, `ancestors`, and `hasMoreAncestors` |
| `PUT /api/workspaces/{workspaceId}/articles/{id}/parent` | Required `parentId` (UUID or explicit null to move to root) and `expectedStructureVersion` (positive integer) | `200` with the Article's structural fields |

Both use owner-authorized workspace selection. In the context response, `article` has the same
fields as the move response: `id`, `workspaceId`, `parentId`, `status`, and `structureVersion`.
`status` is the Article's explicit lowercase status. Scoped Article create, read, and content
update responses also contain `status` and `structureVersion`. Their revision token and revision
content have the same meaning as before. Legacy fixed-workspace HTTP responses keep their original
shape.

`ancestors` excludes the subject. Each entry has `id`, `parentId`, and `title` from its committed
current revision, all within `article.workspaceId`. A root yields an empty array and
`hasMoreAncestors: false`. For deeper Articles the closest 100 ancestors are returned, ordered
from farthest returned ancestor to direct parent. When `hasMoreAncestors` is true, request context
for the first returned ancestor to continue toward the root. Each request reads one
committed view. Missing, foreign, or effectively archived subjects all return
`404 article-not-found`. MCP `get_context` uses the same application result with the workspace
bound by its host. [MCP tool schemas](mcp.md#tool-schemas)

| Move result | HTTP status and problem type |
| --- | --- |
| Invalid ID, omitted/malformed parent, missing or non-positive version, or self-parent | `400 urn:knowledge:problem:validation` |
| Subject or destination absent, foreign, or unsupported | `404 urn:knowledge:problem:article-not-found` |
| Stale structure version | `409 urn:knowledge:problem:structure-conflict`, with `currentStructureVersion` |
| Effectively archived subject or destination | `409 urn:knowledge:problem:article-archived` |
| Destination underneath the subject | `409 urn:knowledge:problem:hierarchy-conflict` |

After a successful move, refresh the affected parent or root lists and any displayed ancestor
path. Existing page cursors still represent live lists, so a change can move an item across a
cursor boundary.

### Archive and restore

An Article is effectively active when its own status and every ancestor's status are active.
Archive and restore change only the selected Article's explicit status and require active
ancestors. With a current token, asking to archive an explicitly archived Article or restore an
explicitly active Article is a no-op if its ancestors are active. A blocked status change, move,
or relation mutation involving an effectively archived Article returns an archived-state
conflict (409). Recovery restores a blocking ancestor first.

Ordinary root and child lists, `hasChildren`, direct Article reads, revision history and exact
reads, context, and search exclude effectively archived Articles. Ordinary reads by ID, content
edits, and content restores report the same result they would for an absent Article.
This applies to legacy fixed-workspace HTTP and local MCP content access as well as scoped HTTP,
so changing transports cannot bypass archive. Creating below an effectively archived parent
returns the existing parent-not-found result. Evaluate ancestry, visibility, and returned data
in the same committed view for each read. The search projection can retain indexed revisions
while their branches are hidden. Continuation pages remain live.

Scoped, owner-authorized recovery discovery and reads include archived Articles. They expose
the current parent, explicit status, effective status, and structure version so callers can
identify the ancestor that needs to be restored. For example, with active `A → B → C` in
parent-to-child order, archive `C` and then `A`. Restore `A` to reveal `A` and `B`. `C`
remains archived and can now be restored separately.

| Scoped route | Input | Success |
| --- | --- | --- |
| `PUT /api/workspaces/{workspaceId}/articles/{id}/status` | `status` (`"archived"` to archive or `"active"` to restore), `expectedStructureVersion` (positive integer) | `200` with `id`, `workspaceId`, `parentId`, `status`, and `structureVersion` |
| `GET /api/workspaces/{workspaceId}/articles/recovery` | Optional `parentId`, `pageSize`, and `cursor` | `200` with a page of Article summaries including `status`, `effectiveStatus`, and `structureVersion` |
| `GET /api/workspaces/{workspaceId}/articles/{id}/recovery` | None | `200` with the status write's response fields plus `effectiveStatus` |

Recovery lists roots when the parent is omitted and direct children when supplied. An archived
parent is selectable for recovery. In a recovery summary, `hasChildren` counts both active and
archived direct children. Use the same page size and ordering rules as ordinary lists. Recovery
cursors bind to the recovery route and cannot be used with ordinary lists. Recovery routes expose
structural metadata, and the recovery list includes the title and revision identifiers.

| Result | HTTP status and problem type |
| --- | --- |
| Invalid ID, status input, or expected version | `400 urn:knowledge:problem:validation` |
| Article or selected parent absent, foreign, or unsupported | `404 urn:knowledge:problem:article-not-found` |
| Stale structure version on a status change | `409 urn:knowledge:problem:structure-conflict`, with `currentStructureVersion` |
| An ancestor blocks a status change | `409 urn:knowledge:problem:article-archived` |

When blocked by an ancestor, use recovery metadata to walk toward the root, restore the blocking
ancestors from the top down, and re-read the Article's structure version before retrying. Refresh
affected navigation and search views after a committed status change. Use the restored Article's
original ID and revision IDs to reopen it.

### Typed relations

All three types connect two distinct effectively active Articles in one workspace at creation.
Type and endpoints are fixed for the life of a relation ID. A removed edge has no effect on
uniqueness or traversal. A later create of the same edge receives a fresh ID.

| Type | Meaning and direction | Duplicate live edge | Cycles |
| --- | --- | --- | --- |
| `relates_to` | Symmetric. List once per endpoint with undirected orientation. Store endpoints in ascending canonical UUID order. | Either endpoint order | Allowed |
| `depends_on` | Source depends on target. Outgoing at source, incoming at target. | Same ordered pair | Forbidden along `depends_on` edges |
| `supersedes` | Source replaces target. Outgoing at source, incoming at target. Relation creates no status transition. | Same ordered pair | Forbidden along `supersedes` edges |

Unsupported types and self-links are validation errors (400). Duplicates and directed cycles
are relation conflicts (409). The same pair can use different types. Mixed-type paths do not
count toward a directed cycle. Check reachability from target to source against all live edges
of that type in the workspace, including retained edges hidden by archive. Bounded public
relation pages do not bound this check.

Archive leaves relation IDs and provenance intact, and ordinary relation lists omit links whose
other endpoint is effectively archived. A listing for an effectively archived subject returns
not found. Create and first removal check eligibility under the write guard before committing.
Creation and removal provenance use the trusted actor and server UTC time. Endpoint revision
and structure versions play no part in relation writes. Remove by exact ID and record removal
once. Repeating removal of that scoped ID succeeds as a no-op even if an endpoint was
subsequently archived. Missing and foreign relation IDs both return not found. Repeating create
while the equivalent edge is live returns a duplicate conflict. After removal, create is a
fresh operation, so a client recovering from an uncertain create should first check the
relation list.

#### HTTP routes

| Method and path | Request | Success |
| --- | --- | --- |
| `POST /api/workspaces/{workspaceId}/articles/{id}/relations` | JSON with `targetId` and `type`. The path Article is the source for directed types. | `201 Created` with a relation object and the exact relation URI in `Location` |
| `GET /api/workspaces/{workspaceId}/articles/{id}/relations` | Optional `pageSize` (default 50, range 1–100) and opaque `cursor` | `200 OK` with `items`, nullable `nextCursor`, and `relatedArticles`. An active Article with no visible links returns an empty page. |
| `DELETE /api/workspaces/{workspaceId}/relations/{relationId}` | The exact relation URI returned by create | `204 No Content`, including a repeat after removal |

Relation objects return `id`, `workspaceId`, `sourceId`, `targetId`, `type`, `direction`,
`createdAt` (UTC), and `createdBy`. IDs use canonical lowercase hyphenated UUIDs. The direction is
relative to the Article in the path. On create, directed relations are `outgoing`. On listing,
they are `outgoing` at the source and `incoming` at the target. A symmetric relation returns
`undirected` at both endpoints. Endpoint IDs can be opened through the scoped Article routes.

`relatedArticles` contains one `{id, title}` entry per distinct opposite endpoint in the returned
page. Titles come from the endpoints' current revisions within the same authorized read as the
visible relations. Both arrays are empty when there are no visible links.

The list returns immediate links ordered by creation time and relation ID, ascending. The same
page size, Article, workspace, and authorized actor are required to continue. Each request
reauthorizes the workspace and reads the current graph. Changes before the cursor require a
refresh from the first page to become visible.

| Status | Problem Details type suffix and condition |
| --- | --- |
| 400 | `validation` for invalid IDs, request fields, pagination, or self-links |
| 404 | `workspace-not-found` for absent or unauthorized workspaces, `article-not-found` for absent or foreign endpoints or an unavailable list subject, and `relation-not-found` for absent or foreign relation IDs |
| 409 | `article-archived` when a current endpoint is effectively archived on create or first removal |
| 409 | `relation-conflict` with `reason` set to `duplicate` or `cycle` |

Problem Details types use the `urn:knowledge:problem:` prefix.

MCP `link_knowledge` and `get_related_knowledge` use the same creation and listing services and
return the same relation objects and conflict reasons. [MCP tool schemas](mcp.md#tool-schemas)
