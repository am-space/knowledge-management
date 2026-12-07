# ADR-0008: Article structure and relation audit

- **Status:** Accepted
- **Date:** 2026-12-07
- **Deciders:** Project maintainers

## Context

[ADR-0004](0004-explicit-revision-version-and-trusted-workspace-context.md) gives content edits an
explicit expected revision version and keeps each accepted revision immutable.
[ADR-0005](0005-authorized-workspace-routes-and-initial-hierarchy.md) records the first parent
assignment using the node's creation metadata. Moves, archive and restore, and relation changes
need concurrency and provenance rules before those operations can ship.

## Decision

Keep content revisions, Article structure, and relations on separate lifecycles.

- An Article's live parent and explicit status share a per-Article structure version. Each
  accepted change to either increments that version and appends an immutable audit record in the
  same transaction. The caller supplies the expected structure version. Initial structure starts
  at 1 with the original parent, creator, and creation time preserved. Existing nodes and
  revisions retain their identities. Content edits and content restores use the revision version.
- A move changes the selected Article's parent. Descendants follow through their existing
  parent links. A move requires an effectively active Article and destination and must preserve
  an acyclic hierarchy.
- Archiving changes the selected Article's explicit status. An archived ancestor makes its
  descendants effectively archived. Restoring an ancestor reveals descendants whose paths
  are now entirely active. Each explicitly archived descendant stays archived until separately
  restored. Ordinary reads and writes honor effective status. Authorized recovery can inspect
  archived state.
- A relation has a stable, server-assigned ID, immutable creation provenance, and an optional
  write-once removal record. Create validates the live graph. Removal addresses the exact ID,
  so retrying it cannot remove a later edge between the same endpoints. Relations use stable
  Article identities and leave both endpoint versions alone. Archive retains edges and hides
  those with an effectively archived endpoint from ordinary relation reads.
- `relates_to` is symmetric and permits cycles. `depends_on` and `supersedes` are directional
  and separately acyclic. Every type prohibits self-links and duplicate live edges. Directed
  cycle checks include retained edges with archived endpoints, so restore cannot introduce a
  cycle.
- Checks that depend on the hierarchy, status, or graph run within the write transaction.
  Serialize dependent writes within a workspace on PostgreSQL, and acquire the write
  transaction before dependent reads on SQLite. Apply the same guard to content writes and
  child creation when they depend on effective status. State, version, and audit commit together.

## Consequences

- Revision history still answers what content was accepted. Creation metadata and audit records
  explain who changed structure or relations and when.
- The structure version protects an Article's own parent and explicit status. Ancestor changes
  can affect visibility and path while leaving that version intact. Clients must refresh
  affected tree and search views after structural changes.
- Retained relation removals require storage and a uniqueness constraint scoped to live
  edges. Restoring an Article can make existing relations visible again.
- The initial write guard trades some concurrency within a workspace for straightforward
  cycle and archive checks across multiple nodes. Both providers must satisfy the same observable
  contract.
- The runtime behavior ships through [moves (#39)](https://github.com/am-space/knowledge-management/issues/39),
  [archive and restore (#40)](https://github.com/am-space/knowledge-management/issues/40), and
  [typed relations (#41)](https://github.com/am-space/knowledge-management/issues/41).

## Alternatives considered

- Put moves and status changes in content revisions. This would add copies of Markdown to
  revision history and cause unrelated content conflicts.
- Use a token for the subject row alone. This would still allow competing writes to other rows
  to create cycles or commit under a concurrently archived ancestor.
- Archive by rewriting every descendant. Restoring an ancestor would then require distinguishing
  independently archived descendants from those changed by the cascade.
- Delete relation rows on removal or archive. This would lose provenance or require another
  record to distinguish a removed relation from a later edge between the same Articles.

## Related documentation

- [Article structure and relation contracts](../knowledge-contracts.md#article-structure-and-relation-contracts)
- [Conceptual database schema](../database-schema.md#structural-provenance)
- [Cross-provider acceptance matrix](../testing.md#article-structure-and-relation-acceptance-matrix)
- [Decision issue #37](https://github.com/am-space/knowledge-management/issues/37)
