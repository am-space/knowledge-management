# Local mode

Local mode provides a self-contained personal installation using SQLite.

## Configuration and startup

SQLite is the default profile. Its default database is
`src/Knowledge.Server/data/knowledge.db`, which is excluded from version control. Start it with:

```bash
dotnet run --project src/Knowledge.Server --urls http://localhost:5080
```

Override settings with standard ASP.NET Core configuration, for example
`Persistence__SqliteConnectionString`. Local mode enables SQLite foreign keys, connection pooling,
and a 30-second busy timeout. `LocalWorkspace__OwnerDisplayName` and
`LocalWorkspace__WorkspaceName` customize the names created on first startup. They do not select or
change the trusted identities. Local mode remains a single-process profile.

For PostgreSQL development:

```bash
docker compose up --detach --wait postgres
Persistence__Provider=PostgreSql \
Persistence__PostgreSqlConnectionString='Host=localhost;Port=54329;Database=knowledge_test;Username=knowledge;Password=knowledge-dev-only' \
dotnet run --project src/Knowledge.Server --urls http://localhost:5080
```

The Compose credentials are development-only defaults and can be overridden through the variables
shown in `.env.example`.

## Available experience

- Start one application process without requiring PostgreSQL or Docker.
- Store knowledge in one configurable SQLite database file.
- Bootstrap a personal workspace, then create, list, rename, and switch owned workspaces in
  the browser or through HTTP.
- Browse workspace roots and direct children, and create, reopen, edit, preview, and save Articles.
- Preserve immutable revisions and report stale saves as conflicts.
- List, read, and restore Article revisions through the
  [scoped HTTP API](knowledge-contracts.md#article-revision-history).
- Connect an MCP client to create, read, edit, and search Articles, explore ancestor context
  and revision history, and create and list typed relations.
- Choose **Download workspace export** in the web workspace picker to save an owned workspace,
  including archived Articles and history. The same export is available through HTTP.
  [Workspace export](workspace-portability.md#download-a-workspace)
- Import a portable workspace file into an empty workspace you own. See the
  [local import procedure](workspace-portability.md#import-a-workspace-locally).

Start the web client separately with `npm run dev --prefix src/Knowledge.Web`. The tree discovers
saved Articles from the selected workspace on the server. See [local MCP](mcp.md) to enable the
endpoint, connect a client over loopback, and select the workspace in server configuration.

## Shipped local identity and workspace resolution

Startup idempotently provisions one configured local owner, an owner membership, and one personal
workspace in one transaction after applying SQLite migrations. The owner and workspace use stable
application-defined IDs, so restarting resolves the same records without creating duplicates. A
startup failure rolls back all provisioning and stops the host with an actionable log message.

The trusted local host exposes the resolved owner and original personal workspace through the legacy
Article application context. Client-supplied route values, headers, query parameters, request bodies,
database paths, or IDs cannot override that legacy scope. The PostgreSQL profile does not register
this initializer or local context. Until hosted authentication
provides a trusted identity and membership resolver, it registers a denied workspace context so
knowledge requests return the documented `403` response instead of selecting an untrusted tenant.

Knowledge persistence remains explicitly filtered by the resolved workspace ID. This keeps the
local shortcut at the host boundary and preserves the same application and persistence contract
needed by the future authenticated server profile. See
[Knowledge application and HTTP contracts](knowledge-contracts.md) and
[ADR-0004](adr/0004-explicit-revision-version-and-trusted-workspace-context.md).

## Milestone 2 workspace behavior

[ADR-0005](adr/0005-authorized-workspace-routes-and-initial-hierarchy.md) adds personal workspace
management and authorized selection while retaining the bootstrap identities and existing Article
routes. The [Milestone 2 contract](knowledge-contracts.md#milestone-2-workspaces-and-navigation-contract)
defines the routes, response shapes, pagination, validation, and errors.

The trusted local owner may create, list, rename, and select workspaces where they have an `Owner`
membership. Creation establishes that membership atomically. Workspace names may repeat; stable IDs
identify them. Rename does not alter identity or bootstrap provenance, and startup must not reset a
saved rename from configuration. Owner, editor, and viewer role management and sharing are deferred.

The host supplies actor identity. `GET /api/workspaces/{workspaceId}` validates a selection, and each
scoped Article request independently resolves its route workspace through the same authorization
service. Missing and unowned selections both return `404`. An unavailable trusted actor returns
`403`, including in the PostgreSQL profile until hosted authentication is available.

Existing `/api/articles` clients always use the original personal workspace. The browser uses
scoped routes and opens the authorized default when there is no remembered selection. Use the
**Active workspace** picker to switch among owned workspaces. If the remembered workspace is
unavailable, use **Open default workspace** or choose another workspace from the picker.

Clearing site storage removes the remembered workspace preference. The server still lists saved
Articles, including Articles created before workspace navigation was introduced. To reopen a nested
Article after reload, switch to its workspace and expand its ancestor branches. See
[frontend navigation](frontend.md#workspace-selection-and-article-navigation) for pagination,
failed requests, and draft protection.

On startup an existing SQLite database applies the generated navigation index migration before
resolving the original owner and personal workspace. The upgrade retains memberships, Article IDs,
null root parents, exact Markdown, revision history, and current pointers. The browser discovers
these rows through the scoped API. The migration and root discovery are verified from the
Milestone 1 schema on both providers. See [testing](testing.md#executable-evidence).

## Preserved semantics

Local mode retains users, workspaces, memberships, stable knowledge-node IDs, immutable revisions,
workspace IDs, and typed Article relations with their creation and removal provenance.

## Search capabilities

The [workspace search HTTP API](knowledge-contracts.md#workspace-article-search) uses SQLite FTS5
to find current Article titles and Markdown and return their matching revision IDs. The
[Article hierarchy API](knowledge-contracts.md#move-and-hierarchy) uses recursive CTEs to read
ancestor paths and validate audited moves. The [typed relation HTTP API](knowledge-contracts.md#typed-relations)
uses indexed relation tables for incoming and outgoing links and recursive queries for directed
cycle checks.

The [archive and recovery routes](knowledge-contracts.md#archive-and-restore) hide archived
branches from navigation, search, and ordinary content access. The workspace owner can discover
those branches in the recovery API and restore them with their Article IDs and revision history
intact.

Local vector search is not part of the accepted initial profile. The application must expose search
capabilities explicitly so callers can omit semantic similarity when it is unavailable. A local
vector extension or in-process index requires a later decision and representative benchmarks.

## Operational limits

- Local mode is intended for one running application instance.
- It does not promise PostgreSQL-equivalent concurrent-write behavior or multi-user isolation.
- The database file and any backups contain user knowledge and must be protected accordingly.
- Background work must remain retryable and idempotent even when executed in the same process.

## Not synchronization

A local database is not an offline replica of a hosted workspace. Bidirectional synchronization
would require change tracking, identity and authorization rules, deletion semantics, conflict
resolution, and encrypted transport. That work is outside the initial local profile.

See [ADR-0002](adr/0002-postgresql-server-and-sqlite-local-profiles.md).
