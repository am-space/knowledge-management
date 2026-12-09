# Milestone 3 — Human and agent surfaces

- **Status:** Completed
- **Parent outcome:** [#34](https://github.com/am-space/knowledge-management/issues/34)
- **Workflow verification:** [#48](https://github.com/am-space/knowledge-management/issues/48) ·
  [PR #63](https://github.com/am-space/knowledge-management/pull/63)
- **Web download:** [#59](https://github.com/am-space/knowledge-management/issues/59)
- **Completing pull request:** [#64](https://github.com/am-space/knowledge-management/pull/64)
- **Roadmap:** [Knowledge Core MVP](../backlog/knowledge-core-mvp-plan.md#milestone-3--human-and-agent-surfaces)

## Delivered outcome

A person in Chromium and a local MCP client can maintain the same project's Articles. The agent
finds a nested requirement by words in its Markdown, reads its ancestor path, appends a revision,
links the requirement to a decision, and reads its immutable history. The person sees the exact
edit, dependency, and history in the web client. Stale saves from either client preserve the
other client's committed revision. The owner can download the shared work from the web workspace
picker or through HTTP and import it into an empty local workspace.

The [local MCP trust model](../adr/0006-local-mcp-streamable-http.md) limits the opt-in endpoint to
loopback on SQLite and derives workspace scope from the trusted host. The
[search decision](../adr/0007-transactional-current-article-search.md),
[structure and relation audit rules](../adr/0008-article-structure-and-relation-audit.md), and
[portability decision](../adr/0009-versioned-workspace-portability.md) define the underlying
behavior on which the HTTP, web, and MCP surfaces depend.

## Exit evidence

The #48 delivery passed `scripts/verify.sh --all` locally with 22 backend unit tests, 32 frontend tests,
145 SQLite and PostgreSQL integration tests, and 6 Chromium tests. The integration results
include all 9 `ArticleMcpTests` cases. The
[pull request checks](https://github.com/am-space/knowledge-management/pull/63/checks) record CI verification.

After adding the browser download in #59, `scripts/verify.sh --all` passed locally with 22 backend
unit tests, 37 frontend tests, 145 SQLite and PostgreSQL integration tests, and 7 Chromium tests.
[PR #64 checks](https://github.com/am-space/knowledge-management/pull/64/checks)

A clean checkout passed `scripts/setup.sh`. The documented startup commands bootstrapped a fresh
SQLite workspace, and the web proxy listed it. The documented SDK discovery command listed all
eight tools on port 5080. Using the [portability guide](../workspace-portability.md), the worked
example imported with its IDs preserved. Exporting it and importing it into a second workspace
remapped two Article IDs, three revision IDs, and one relation ID. The re-export retained the
archived parent, child history with exact CRLF and trailing spaces, audit records, and directed
dependency. A repeat import returned the documented `409` conflict.

| Parent #34 criterion | Evidence |
| --- | --- |
| AC-001 · Local agent workflow | The [client setup instructions](../mcp.md#connect-a-client) include a direct Streamable HTTP discovery check. [`article-mcp.spec.js`](../../tests/Knowledge.E2E.Tests/article-mcp.spec.js) uses the MCP TypeScript SDK to discover and call all eight tools against the SQLite host used by the web client in Chromium. It checks the found revision ID and excerpt, ancestor path, saved Markdown, both directions of the dependency, and exact immutable history. Chromium checks the edit and preview, context, and revision comparison. A stale browser save retains its draft, and a stale agent write leaves the later human revision intact. |
| AC-002 · Full-text search | `ArticleEndpointTests.Search_FindsCurrentContentAndReturnsExactRevisionAcrossEdits` verifies SQLite FTS5 and PostgreSQL search for title and Markdown terms, same-rank ID ordering across pages, excerpts, scoped cursors, archive filtering, and exact historical revision reads after an edit. `ArticleMcpTests` checks matching HTTP and MCP results. [`article-search.spec.js`](../../tests/Knowledge.E2E.Tests/article-search.spec.js) finds and opens a nested body match from the keyboard, with focused continuation and the active workspace applied. |
| AC-003 · Shared contracts | `ArticleMcpTests.DiscoversAllToolsAndSharesTheArticleWorkflowWithHttp` checks identical success and application problem payloads for both provider fixtures, including missing Articles, stale edits, and invalid links. The workspace cases verify that the host selects scope and that foreign IDs, unowned selections, and membership changes are handled without disclosing foreign content. The separate hosted-profile test verifies that PostgreSQL refuses to enable the local endpoint. |
| AC-004 · Web and HTTP workflows | Both-provider `ArticleEndpointTests` cover scoped listing, hierarchy/context, archive/recovery, revisions/restore, relations, and search. Chromium runs the workspace/tree flows, keyboard search, revision comparison, and context workflows including typed relations, stale moves, archive, and ancestor-first recovery. The [frontend reference](../frontend.md) describes the delivered interaction and draft behavior. |
| AC-005 · Portability | The shared MCP scenario verifies the HTTP export of its edited requirement and dependency. [`workspace-export.spec.js`](../../tests/Knowledge.E2E.Tests/workspace-export.spec.js) downloads an export from the workspace picker in Chromium, parses format version 1, and verifies the filename, exact saved revisions, hierarchy, and typed relation while an unsaved draft stays in the editor. `ArticleEndpointTests.WorkspaceImport_RoundTripsExportAndRemapsReferences` runs on both providers and checks exact revisions, parent and audit references, active and removed relations, preserved available IDs, remapped colliding IDs, and repeat-import conflicts. The [portability guide](../workspace-portability.md) documents the interchange format and commands. |

The [verification reference](../testing.md#executable-evidence) lists the reusable suites. Hosted
authentication, vector retrieval, and synchronization are outside this delivery.
