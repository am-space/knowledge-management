# Local MCP

The local SQLite server exposes three Article tools over Streamable HTTP at `/mcp`. MCP, the
HTTP API, and the web editor share one application process and one SQLite database.
The [Article search contract](knowledge-contracts.md#workspace-article-search) defines the arguments
and response page for the planned `search_knowledge` tool.

## Connect a client

Start the server from the repository root with the local MCP endpoint enabled.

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
      "tools": ["create_knowledge", "get_knowledge", "update_knowledge"]
    }
  }
}
```

Start an interactive session with `copilot` and run `/mcp get local-knowledge` in that session to
check the connection status and see the tools the server provides.
[GitHub Copilot CLI MCP configuration](https://docs.github.com/en/copilot/how-tos/copilot-cli/customize-copilot/add-mcp-servers#managing-mcp-servers)

Use the `/mcp` URL directly in other native Streamable HTTP clients.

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
absent or unowned selection returns `workspace-not-found`. Calls accept Article and parent IDs.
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

Supply UUIDs in lowercase hyphenated form. Titles and Markdown follow the
[Article application rules](knowledge-contracts.md#application-operations). Markdown can be
empty and round-trips exactly, including line endings and trailing whitespace. To update an
Article, pass the `currentRevision.version` you read as `expectedRevisionVersion`. The update
appends a revision and preserves the Article ID, parent, and history.

Each successful call returns the same
[Article representation](knowledge-contracts.md#move-and-hierarchy) as the scoped HTTP API,
including `workspaceId`, nullable `parentId`, `status`, and `structureVersion`. The Article is available in
`structuredContent` and as JSON in the first `content` text block. Both include the exact current
Markdown and current revision's ID, version, title, and provenance.

The [hierarchy context contract](knowledge-contracts.md#move-and-hierarchy) describes the
application result for the upcoming `get_context` tool. Its ancestors are workspace-scoped,
exclude the subject, and come from one committed read. A root has an empty list.

Local MCP content tools follow the [archive visibility rules](knowledge-contracts.md#archive-and-restore).
An archived Article or descendant is unavailable to get and update, and cannot be selected as a
parent for create. The workspace owner manages archive and recovery through scoped HTTP.

## Tool errors

Known tool failures set `isError: true` and return a problem object in `structuredContent` and
the JSON text block. Each object has a `type` with prefix `urn:knowledge:problem:` and a human-readable
`title`. Use the type and extensions in client code. MCP handles malformed protocol messages,
unknown tool names, and arguments that fail protocol input binding.

| Problem suffix | Meaning | Extensions | Scoped HTTP equivalent |
| --- | --- | --- | --- |
| `validation` | Invalid Article values, identifier, or an unsupported argument | `errors`, a map of field names to arrays of messages | `400` |
| `article-not-found` | The Article or requested parent is unavailable in the selected workspace | | `404` |
| `revision-conflict` | The saved current revision differs from the expected version | `currentRevisionVersion` | `409` |
| `workspace-not-found` | Configured workspace absent or unavailable to the local owner | | `404` |
| `workspace-access-denied` | Trusted actor context unavailable | | `403` |
| `unexpected` | An unexpected Article operation failure | | `500` |

The client should read the latest Article and reconcile changes before trying another update after
a conflict. Invalid calls and stale writes leave saved content unchanged.
