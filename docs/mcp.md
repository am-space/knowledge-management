# Local MCP

The local SQLite server exposes eight Article tools over Streamable HTTP at `/mcp`. MCP, the
HTTP API, and the web editor share one application process and one SQLite database.

## Connect a client

From a fresh checkout, run `scripts/setup.sh` to restore the server, web client, and verification
dependencies. Then start the server from the repository root with the local MCP endpoint enabled.

```bash
LocalMcp__Enabled=true \
dotnet run --project src/Knowledge.Server --no-launch-profile --urls http://127.0.0.1:5080
```

For GitHub Copilot CLI on the same machine, add this entry to `~/.copilot/mcp-config.json` or to
the repository root `.mcp.json`.

```json
{
  "mcpServers": {
    "local-knowledge": {
      "type": "http",
      "url": "http://127.0.0.1:5080/mcp",
      "tools": [
        "create_knowledge", "get_knowledge", "update_knowledge", "search_knowledge",
        "get_context", "link_knowledge", "get_related_knowledge", "get_history"
      ]
    }
  }
}
```

Start an interactive session with `copilot` and run `/mcp get local-knowledge` in that session to
check the connection status and see the tools the server provides.
[GitHub Copilot CLI MCP configuration](https://docs.github.com/en/copilot/how-tos/copilot-cli/customize-copilot/add-mcp-servers#managing-mcp-servers)

Use the `/mcp` URL directly in other native Streamable HTTP clients.

To verify discovery without a Copilot account, run the installed MCP client SDK from the repository
root in a separate terminal. [MCP TypeScript client](https://github.com/modelcontextprotocol/typescript-sdk/blob/main/docs/clients/connect.md)

```bash
(
  cd tests/Knowledge.E2E.Tests
  node --input-type=module <<'JS'
import { Client, StreamableHTTPClientTransport } from '@modelcontextprotocol/client'

const client = new Client({ name: 'local-knowledge-check', version: '1.0.0' })
try {
  await client.connect(new StreamableHTTPClientTransport(new URL('http://127.0.0.1:5080/mcp')))
  const { tools } = await client.listTools()
  console.log(tools.map(tool => tool.name).sort().join('\n'))
} finally {
  await client.close()
}
JS
)
```

The output lists the eight names in [Tool schemas](#tool-schemas). Use
[`scripts/verify.sh --e2e`](testing.md#verification-lanes) to exercise tool calls and Chromium
together against an isolated SQLite workspace.

Start the web client in a second terminal to see the same Articles.

```bash
KNOWLEDGE_API_PROXY_TARGET=http://127.0.0.1:5080 npm run dev --prefix src/Knowledge.Web
```

When using an alternate port, update both the MCP URL and the web client's proxy target. Reload
the tree or reopen an Article to read an agent edit. A browser save started from an older revision
reports a conflict and retains the unsaved draft.

## Trusted workspace

The server runs tools as the trusted local owner and selects that owner's original personal
workspace by default. To work in another owned workspace, obtain its `id` from
`GET /api/workspaces` and set `LocalMcp__WorkspaceId` to that lowercase hyphenated UUID when
starting the server. Select the same workspace in the web picker to see its Articles. Restarting
the server with a different value changes its MCP workspace. Web selections apply to web
requests independently.

Each tool call checks the configured workspace against the local owner's current membership. An
absent or unowned selection returns `workspace-not-found`. Calls can accept Article IDs for
the subject, parent, or target as specified below.
Workspace IDs, actor IDs, and database settings belong to server configuration and trusted host
context. Explicit scope is enforced in the Article queries.

The endpoint is disabled by default and enabling it requires the SQLite profile. It accepts
loopback connections with Host `127.0.0.1`, `localhost`, or `[::1]`, and rejects requests carrying
an `Origin` header. The single-user local profile grants eligible clients the privileges of the
local owner, so run it on a trusted machine and connect directly to the loopback address. See
[ADR-0006](adr/0006-local-mcp-streamable-http.md) for the trust model.

## Tool schemas

`tools/list` publishes each tool's JSON Schema for input and successful output. Each input schema
rejects undeclared arguments.

| Tool | Required arguments | Optional arguments |
| --- | --- | --- |
| `create_knowledge` | `title` string, `contentMarkdown` string | `parentId` UUID string or null. Omit it or use null for a root. |
| `get_knowledge` | `id` UUID string | |
| `update_knowledge` | `id` UUID string, `expectedRevisionVersion` positive integer, `title` string, `contentMarkdown` string | |
| `search_knowledge` | `q` string, with a letter or number in at most 200 UTF-16 code units | `pageSize` integer, `cursor` string or null |
| `get_context` | `id` UUID string | |
| `link_knowledge` | `id` source Article UUID string, `targetId` Article UUID string, `type` string (`relates_to`, `depends_on`, or `supersedes`) | |
| `get_related_knowledge` | `id` UUID string | `pageSize` integer, `cursor` string or null |
| `get_history` | `id` UUID string | `pageSize` integer, `cursor` string or null |

Supply UUIDs in lowercase hyphenated form. Titles and Markdown follow the
[Article application rules](knowledge-contracts.md#application-operations). Markdown can be
empty and round-trips exactly, including line endings and trailing whitespace. To update an
Article, pass the `currentRevision.version` you read as `expectedRevisionVersion`. The update
appends a revision and preserves the Article ID, parent, and history.

### Successful results

The result is available in `structuredContent` and as JSON in the first `content` text block.
The payload matches the scoped HTTP response body for the same operation.

| Tool | Result |
| --- | --- |
| `create_knowledge`, `get_knowledge`, `update_knowledge` | Article with `id`, `workspaceId`, nullable `parentId`, `type`, `status`, `structureVersion`, `createdAt`, `createdBy`, and the exact `currentRevision`. [Article contract](knowledge-contracts.md#move-and-hierarchy) |
| `search_knowledge` | Page of current matches with `id` (Article ID), `workspaceId`, `title`, `revisionId`, `revisionVersion`, and `excerpt`. Title matches for all terms come first, and equal ranks are ordered by Article ID. Use the Article and revision IDs to locate the exact content even after a later edit. [Search contract](knowledge-contracts.md#workspace-article-search) |
| `get_context` | `article` (`id`, `workspaceId`, `parentId`, `status`, `structureVersion`), `ancestors` (entries with `id`, `parentId`, `title`), and `hasMoreAncestors`. A root has no ancestors. The closest 100 ancestors are ordered from farthest returned to direct parent. If truncated, request context for the first returned ancestor to continue toward the root. [Context contract](knowledge-contracts.md#move-and-hierarchy) |
| `link_knowledge` | Relation with `id` (relation ID), `workspaceId`, `sourceId`, `targetId`, `type`, `direction`, `createdAt`, and `createdBy`. A directed relation is `outgoing` from the supplied source. The stored endpoints of a symmetric relation use canonical ID order. [Relation contract](knowledge-contracts.md#typed-relations) |
| `get_related_knowledge` | Page of the same relation objects, ordered by creation time then relation ID, ascending, with `relatedArticles` containing each opposite endpoint's `id` and current `title`. `direction` is relative to the requested Article and can be `outgoing`, `incoming`, or `undirected`. [Relation contract](knowledge-contracts.md#typed-relations) |
| `get_history` | Page of immutable revisions, newest version first, including the current revision. Each revision has `id` (revision ID), `version`, `title`, exact `contentMarkdown`, `createdAt`, and `createdBy`. [Revision history contract](knowledge-contracts.md#article-revision-history) |

Pages contain `items` and nullable `nextCursor`. The default `pageSize` is 50 and the valid range
is 1–100. Pass a non-null `nextCursor` unchanged with the same tool, page size, and search query
or Article ID. Each cursor is bound to the workspace and trusted actor, and every call checks
current authorization. A null cursor marks the final page. Omit the cursor or pass null to refresh.

Search omits archived branches. Context and history require an effectively active Article.
A relation list requires an effectively active subject and omits links to archived branches.
Link creation requires two active endpoints. Archive and recovery are available through scoped HTTP.
[Archive visibility rules](knowledge-contracts.md#archive-and-restore)

## Tool errors

Known tool failures set `isError: true` and return a problem object in `structuredContent` and
the JSON text block. Each object has a `type` with prefix `urn:knowledge:problem:` and a human-readable
`title`. Use the type and extensions in client code. MCP handles malformed protocol messages,
unknown tool names, and arguments that fail protocol input binding.

| Problem suffix | Meaning | Extensions | Scoped HTTP equivalent |
| --- | --- | --- | --- |
| `validation` | Invalid Article values, identifier, or an unsupported argument | `errors`, a map of field names to arrays of messages | `400` |
| `article-not-found` | The requested Article, parent, or relation endpoint is unavailable in the selected workspace | | `404` |
| `revision-conflict` | The saved current revision differs from the expected version | `currentRevisionVersion` | `409` |
| `article-archived` | A link endpoint is effectively archived | | `409` |
| `relation-conflict` | An equivalent live link already exists, or the directed link would create a cycle of its type | `reason` (`duplicate` or `cycle`) | `409` |
| `workspace-not-found` | Configured workspace absent or unavailable to the local owner | | `404` |
| `workspace-access-denied` | Trusted actor context unavailable | | `403` |
| `unexpected` | An unexpected Article operation failure | | `500` |

After a revision conflict, read the current Article and reconcile changes before trying another
update. For a duplicate link, read the relation list to locate the existing edge. For a cycle,
review the direction and relation type before attempting a different link. For an invalid cursor,
restart from the first page with the intended query or Article ID.
