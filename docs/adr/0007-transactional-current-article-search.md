# ADR-0007: Transactional search of current Article revisions

- **Status:** Accepted
- **Date:** 2026-12-06
- **Deciders:** Project maintainers

## Context

Workspace search needs to find words in saved Article titles and Markdown. Each hit must identify
the immutable revision that supplied the match. Article writes switch a current-revision pointer
inside the same transaction that inserts the revision.

## Decision

Index one document per Article with a current revision. Populate existing documents in each provider
migration and maintain the projection with database triggers on the current pointer. Use FTS5 with
SQLite and a GIN-indexed text search vector with PostgreSQL. Read only eligible nodes in the
authorized workspace and match the index row against the current pointer and its scoped revision.

The shared application service accepts literal terms and returns bounded pages. Rank matches whose
title contains every term ahead of other matches. Break ties by the canonical node ID. Pagination
uses the rank and node ID and binds each cursor to the authorized workspace, actor, query, and page
size.

## Consequences

The indexed revision and the current pointer become visible together. A failed write rolls both
back. Search can omit archived nodes using their live status and return the same revision ID even
when the client opens it after an edit.

Each persistence provider owns its tokenizer and excerpt generator. Schema changes that rebuild
SQLite's node table must preserve or recreate the database triggers. Derived index data can be
rebuilt from nodes and their current revisions.

## Alternatives considered

- Index all revisions and filter historical hits after matching. That grows the searchable corpus
  with every edit even though workspace search considers current content.
- Refresh the projection asynchronously. This introduces a period where a committed edit is missing
  from search and requires a durable handoff and retries.

## Related documentation

- [Article search contract](../knowledge-contracts.md#workspace-article-search)
- [Provider projections](../database-schema.md#article-search-projections)
