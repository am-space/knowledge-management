# ADR-0006: Serve local MCP through the SQLite application host

- **Status:** Accepted
- **Date:** 2026-12-06
- **Deciders:** Project maintainers

## Context

The local web editor and an agent need to see and edit the same saved Articles. The SQLite
profile runs a single application instance. Article writes use immutable revisions and an
explicit version check. Each workspace selection requires a trusted local actor and a persisted
owner membership.

## Decision

The SQLite host can opt into a stateless Streamable HTTP endpoint at `/mcp`. It accepts direct
loopback connections with an allowlisted loopback Host and rejects browser Origin headers. A
native client on the local machine operates with the same trusted owner as the web API. This
endpoint belongs to the single-user local profile. Keep the listener on loopback and connect
clients directly on the same machine. [MCP Streamable HTTP transport](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports#streamable-http)

The host selects the original personal workspace or an explicit workspace ID from startup
configuration. Each tool call uses the workspace service to authorize the selected workspace for
the trusted actor and passes that authorized context to the Article service. Tool arguments
contain operation data such as Article IDs and content. They cannot select an actor, workspace, or
database.

## Consequences

The web API and MCP share migrations, authorization, SQLite persistence, and revision semantics
within one server process. A change to the host selection requires a restart. MCP clients need
Streamable HTTP support and access to the loopback listener. A hosted MCP endpoint requires
authenticated identity and workspace resolution in the hosted profile.

## Alternatives considered

- A stdio server with its own database access would run alongside the web process. Supporting
  their shared file would change the single-process SQLite profile.
- A stdio adapter that forwarded to the running host would preserve one database owner and
  require a separate client-launched process and forwarding layer.

## Related documentation

- [Local MCP connection and tool contracts](../mcp.md)
- [Local SQLite profile](../local-mode.md)
- [Local revision and workspace context decision](0004-explicit-revision-version-and-trusted-workspace-context.md)
- [Owner-authorized workspace selection decision](0005-authorized-workspace-routes-and-initial-hierarchy.md)
