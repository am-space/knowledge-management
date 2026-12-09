# Architecture

## System shape

The application is a feature-oriented modular monolith implemented with .NET 10 and ASP.NET Core.
It exposes Article and personal workspace application services through HTTP. The React client uses
scoped Article routes that authorize each workspace request and support root and direct-child
navigation. During development, Vite serves the client and proxies HTTP requests. Native clients
can create, read, edit, and search Articles, retrieve context and history, and create and list
typed relations through the opt-in [local MCP endpoint](mcp.md).
The scoped HTTP search route queries current Article titles and Markdown on both providers.

```mermaid
flowchart TD
    Web["React editor and preview"] --> Http["HTTP adapters"]
    Agent["Local agent"] --> Mcp["Loopback MCP adapter"]
    Mcp --> WorkspaceService
    Mcp --> ArticleService
    Mcp --> ArticleSearchService
    Mcp --> StructureServices["Hierarchy and relation services"]
    Http --> ArticleService["ArticleService"]
    Http --> ArticleSearchService["ArticleSearchService"]
    Http --> StructureServices
    Http --> WorkspaceService["WorkspaceService"]
    Context["Trusted local actor and default workspace"] --> WorkspaceService
    Context --> ArticleService
    WorkspaceService -->|"Authorized workspace"| ArticleService
    WorkspaceService -->|"Authorized workspace"| ArticleSearchService
    WorkspaceService -->|"Authorized workspace"| StructureServices
    WorkspaceService --> Domain["Workspace ownership"]
    ArticleService --> RevisionDomain["Nodes and immutable revisions"]
    WorkspaceService --> Persistence["EF Core persistence"]
    ArticleService --> Persistence
    ArticleSearchService --> Persistence
    StructureServices --> Persistence
    Persistence --> SQLite["SQLite local profile"]
    Persistence --> PostgreSQL["PostgreSQL provider"]
```

The planned modules are:

- **Knowledge:** nodes, immutable revisions, relations, hierarchy, and history.
- **Workspaces:** workspace identity, membership, roles, and authorization.
- **Search:** full-text and semantic retrieval, ranking, and context assembly.
- **Consistency:** impact analysis, deterministic validation, semantic analysis, reports, and
  proposed changes.

Shared infrastructure currently provides relational persistence and health checks. AI providers,
hosted authentication, and background execution remain planned boundaries.

## Dependency rules

- Domain code owns invariants and depends on no delivery, database, or AI technology.
- Features coordinate use cases and may depend on explicit application-facing abstractions.
- HTTP and MCP adapters remain thin and reuse the same feature services.
- Infrastructure implements persistence, search, background, and provider integrations.
- Provider SDK types and SQL dialect details do not appear in Domain or public contracts.

Focused application services are preferred over mechanical one-handler-per-operation classes. A
workflow should become a dedicated component when it develops substantial rules, dependencies, or a
lifecycle of its own.

## Runtime profiles

The same application supports two persistence profiles:

- **Local:** single process, SQLite file, one automatically created personal workspace, and optional
  additional owned workspaces. The same process serves the web API and optional loopback MCP.
- **Server:** PostgreSQL persistence is implemented and tested; hosted authentication, multi-user
  deployment, `pgvector`, and optional `ltree` are planned. Article and workspace HTTP calls fail
  closed with `403` until the host supplies a trusted actor and workspace resolver.

Both profiles preserve stable identifiers, revision behavior, workspace ownership, use cases, and
Article application contracts. The local MCP adapter authorizes its host-selected workspace
through the same workspace service used by scoped HTTP requests.

Local mode runs as a standalone store. The owner can download a consistent workspace snapshot
through the [portability API](workspace-portability.md). The same versioned format defines the
planned local import into an empty workspace. Synchronization requires a separate decision.

## Knowledge rules and planned extensions

- A knowledge node has stable identity; content edits create immutable revisions.
- The parent relationship is the portable hierarchy source of truth.
- Canonical semantic relations are stored structurally, not only as Markdown links.
- Workspace boundaries apply to nodes, revisions, relations, derived data, and traversal.
- AI consistency checks create reports, issues, and proposals rather than silently changing accepted
  knowledge.
- Embeddings and other derived artifacts identify the exact revision from which they were produced.

## Physical organization

Production code is under `src/`; .NET verification projects are under `tests/`. The server remains a
single primary application assembly initially. Module-internal `Domain`, `Features`, `Presentation`,
and `Infrastructure` folders should be added as real code requires them rather than as empty layers.

Accepted rationale is recorded in [ADR-0001](adr/0001-feature-oriented-modular-monolith.md).
