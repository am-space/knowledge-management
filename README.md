# Knowledge Management

An AI-native knowledge management system for humans and agents. The product combines hierarchical
organization, semantic graph relations, immutable revisions, workspace isolation, hybrid retrieval,
impact analysis, and consistency checking.

## Status

The local SQLite profile provisions a personal workspace. Use the web client to manage owned
workspaces, discover saved Articles from the server, and create, reopen, edit, and preview Markdown
Articles at the root or under an existing Article. Saves create immutable revisions with explicit
conflict detection. SQLite and PostgreSQL integration tests verify persistence, isolation, and
upgrades. A local agent can create, read, edit, and search Articles, inspect context and revision
history, and create and list typed relations in the same SQLite installation. [Local MCP](docs/mcp.md)
In the web client, search current titles and Markdown from the keyboard, use Article context to
manage hierarchy and relations, and compare or restore revisions. [Web workflows](docs/frontend.md)

The workspace HTTP API can open the exact revision returned by search. Owners can download a
versioned workspace file from the workspace picker and import it through HTTP.
[Search contract](docs/knowledge-contracts.md#workspace-article-search) ·
[Workspace portability](docs/workspace-portability.md)

## Prerequisites and setup

- .NET SDK 10.0.3xx (the patch is selected by `global.json`)
- Node.js 22.23.1 and npm
- Docker with Compose for PostgreSQL development and full integration verification
- Chromium system dependencies for browser tests (see [testing](docs/testing.md))

Prepare a checkout with:

```bash
scripts/setup.sh
```

Run the SQLite server and web client in separate terminals:

```bash
dotnet run --project src/Knowledge.Server --urls http://localhost:5080
npm run dev --prefix src/Knowledge.Web
```

The client is available at `http://localhost:5173`; Vite proxies `/health` and `/api` requests to the server.

Run the full repository verification with:

```bash
scripts/verify.sh --all
```

## Planned runtime profiles

- **Local:** a single application instance using a portable SQLite database.
- **Server:** a hosted multi-user application using PostgreSQL, with `pgvector` and optional `ltree`.

Both providers use the same domain model and Article application contracts. PostgreSQL HTTP Article
requests are denied until a trusted hosted identity resolver is implemented.

## Repository layout

```text
src/
  Knowledge.Server/    ASP.NET Core modular monolith
  Knowledge.Web/       React and TypeScript web client

tests/
  Knowledge.Server.UnitTests/
  Knowledge.Server.IntegrationTests/
  Knowledge.Server.ArchitectureTests/
  Knowledge.E2E.Tests/

docs/                  Reference documentation, ADRs, plans, and history
scripts/               Canonical setup and verification entry points
```

Start with the [documentation index](docs/README.md). The original
[system design](knowledge-management-system-design.md) remains useful background; accepted ADRs and
living reference documentation take precedence when they differ from that initial proposal.
Development work follows the documented [GitHub Issue lifecycle](docs/work-tracking.md), which keeps
delivery status in GitHub and durable plans and decisions in the repository.
