# Milestone 2 — Reliable local navigation and workspaces

- **Status:** Completed
- **GitHub Milestone:** [Milestone 2 — Reliable local navigation and workspaces](https://github.com/am-space/knowledge-management/milestone/2)
- **Parent outcome:** [Issue #20](https://github.com/am-space/knowledge-management/issues/20)
- **Roadmap:** [Knowledge Core MVP](../backlog/knowledge-core-mvp-plan.md)

> [PR #33](https://github.com/am-space/knowledge-management/pull/33) completes
> [verification issue #25](https://github.com/am-space/knowledge-management/issues/25).
> `scripts/verify.sh --all` passed locally with 22 backend unit, 21 frontend, 58 SQLite and
> PostgreSQL integration, and 2 Chromium tests. The
> [PR checks](https://github.com/am-space/knowledge-management/pull/33/checks) record CI verification.
> The parent and milestone close after this PR merges with passing CI and all exit criteria satisfied.

## Outcome and scope

A local user can find all saved Articles from a fresh browser, navigate nested Articles, and organize
knowledge across personal workspaces. Server data is the source of truth for Article discovery;
browser storage may retain optional UI preferences but is never required to recover saved content.

Deliver server-backed root and child listing, root/child Article creation, tree expansion/collapse,
and personal workspace creation, listing, renaming, and switching. Every workspace belongs to the
trusted local owner. Existing Articles and the bootstrapped personal workspace remain discoverable.

## Sequencing and contract decisions

The [Milestone 2 contract](../knowledge-contracts.md#milestone-2-workspaces-and-navigation-contract)
and [ADR-0005](../adr/0005-authorized-workspace-routes-and-initial-hierarchy.md) define scoped routes,
owner-authorized selection, bounded listing, and initial parent provenance.
[ADR-0004](../adr/0004-explicit-revision-version-and-trusted-workspace-context.md) records the
underlying revision and trusted context rules. The [frontend reference](../frontend.md) describes
the delivered selection, reload, and draft behavior.

Resolve workspace selection and authorization before implementing workspace operations. A selected
workspace identifier is only a request to access a workspace: authorize it against the trusted owner
at the application boundary and scope persistence queries explicitly. Define request isolation,
default selection, stale/missing workspace behavior, and compatibility with existing Article routes.
Do not make one browser's selection mutable global state affecting another browser's requests.

Specify root/child listing, deterministic ordering and bounded retrieval, parent validation, and the
representation of parent identity before extending Article creation. A parent is assigned at creation;
reparenting is excluded. Define initial hierarchy provenance without allowing unaudited later moves.
Record durable accepted decisions in a new ADR if needed; do not rewrite accepted ADR-0004.

Implement workspace behavior and then scoped Article listing/creation through application services
and thin HTTP endpoints, followed by the web workflow and end-to-end verification. Preserve exact
Markdown, immutable revisions, concurrency checks, and existing Article identity throughout.
Generate provider migrations with the EF CLI if needed and test upgrades containing existing Articles.

## Exit criteria and review evidence

| Parent #20 criterion | Reviewed evidence |
| --- | --- |
| AC-001 · Server discovery and upgrade | Chromium opens a legacy root and a saved nested Article from a fresh context and reopens the child after clearing storage. `KnowledgeMigrationTests` start from the Milestone 1 schema on both providers and check owner selection, root discovery, stable IDs, exact Markdown, revision history, and the current pointer after upgrading. |
| AC-002 · Nested navigation | Chromium creates a root and a child, collapses and re-expands the tree, and reopens a child beyond the first page after reload. Scoped Article provider and HTTP tests cover direct-child lists, deterministic pagination, and parent eligibility. |
| AC-003 · Personal workspace management | Chromium creates and renames a workspace, then finds it in the picker and switches back to it after reload. `WorkspaceServiceTests` cover ownership and transactional creation on both providers. `WorkspaceEndpointTests` cover HTTP shapes and authorization. |
| AC-004 · Request and workspace isolation | Workspace and Article service tests exercise owner scope. Both-provider scoped Article HTTP tests reject unauthorized selection, cross-workspace reads, writes, and parents. The verified interleaving pauses a child save in one workspace while another workspace is selected and read. Both-provider migration tests exercise the parent, revision, and current-pointer constraints. |
| AC-005 · Draft and response safety | Chromium retains a child draft when a workspace switch is canceled and preserves a draft after a save conflict. `App.test.tsx` covers failed destinations, delayed and superseded responses including A → B → A, and visible error and retry states. |
| AC-006 · Provider, HTTP, and browser verification | The integration suite runs against SQLite and PostgreSQL and checks that hosted HTTP denies requests without a trusted actor. The Chromium suite exercises the local flow through Vite, HTTP, and SQLite. |
| AC-007 · Full verification, references, and archive | The completing pull request records the local `scripts/verify.sh --all` result and runs that same command in the CI integration job. The refreshed [reference index](../README.md) points to the delivered contracts, operations, frontend behavior, and executable evidence. |

Contract decisions shipped in [PR #28](https://github.com/am-space/knowledge-management/pull/28).
Workspace APIs, scoped Article navigation, and the browser workflow shipped in
[PR #29](https://github.com/am-space/knowledge-management/pull/29),
[PR #30](https://github.com/am-space/knowledge-management/pull/30), and
[PR #32](https://github.com/am-space/knowledge-management/pull/32). See the
[executable evidence](../testing.md#executable-evidence) for the suite mapping.

## Non-goals and risks

Defer hierarchy moves, archive/restore, revision history UI and restoration, relations, keyword
search, membership management, sharing, hosted authentication, MCP, and import/export. Deferred scope
remains in the roadmap, without implementation issues for this milestone.

Local mode remains single-process and trusts its local owner; additional personal workspaces do not
turn it into a hosted multi-user service. Browser preferences are disposable. Existing browser-local
Article indexes must no longer be the discovery source, and database upgrades must preserve Articles.
