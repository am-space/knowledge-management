# Knowledge Core MVP Plan

- **Status:** Backlog
- **Date:** 2026-08-30
- **Revised:** 2026-12-12 — personal MVP through Milestone 6; hosted profile after the MVP
- **Owner:** Project maintainers

## Intended outcome

Deliver a usable personal knowledge management product that runs locally with SQLite and exposes
the same knowledge behavior to humans through the web client and to agents through MCP. The MVP
must give a reason to keep knowledge in the system instead of plain files: material knows its
level and status, changes signal what became doubtful or stale, and accepted knowledge rests on
immutable input with recorded provenance.

The hosted multi-user profile, change review, and node rules follow the MVP. Semantic vector
retrieval, AI consistency analysis, and automatic knowledge maintenance remain later capabilities
built on top of this foundation. PostgreSQL provider parity is maintained throughout.

## Product principles

- Deliver the smallest complete vertical slice before broadening the model.
- Preserve workspace ownership and stable identifiers in both local and server profiles.
- Create immutable revisions for accepted content changes.
- Keep HTTP and MCP adapters thin and backed by the same application services.
- Treat external contracts and stored data as durable from their first release.
- Expose provider capabilities explicitly instead of silently degrading behavior.
- Prefer archive and restore over destructive deletion in the initial product.

## Milestone roadmap

| Milestone | Outcome | Scope reference |
| --- | --- | --- |
| Milestone 0 | Executable application, verification, and persistence foundation | [Archived plan](../archive/milestone-0-foundation-plan.md) |
| Milestone 1 | First local vertical slice: personal workspace and revisioned article editing | [Archived plan](../archive/milestone-1-article-plan.md) |
| Milestone 2 | Reliable local navigation and personal workspaces | [Archived plan](../archive/milestone-2-navigation-workspaces-plan.md) |
| Milestone 3 | Complete human and agent surfaces: web workspace, HTTP, MCP, and portability | [Completion record](../archive/milestone-3-human-agent-surfaces-plan.md) |
| Milestone 4 | Node levels, statuses, and traceability | This roadmap |
| Milestone 5 | Change signals and the output layer | This roadmap |
| Milestone 6 | Input layer and tracked sources | This roadmap |
| Milestone 7 | Change review and node rules (after the MVP) | This roadmap |
| Milestone 8 | Hosted multi-user profile with authentication, membership, and deployment (after the MVP) | This roadmap |

GitHub milestones and issues track delivery status. This backlog roadmap retains future scope.
The archived plans above record delivery evidence for Milestones 0–3.
Milestones are delivery boundaries, not separate architectures. Each completed milestone must leave the repository in a verified and usable state.

## Milestone 0 — Executable foundation

Create the .NET solution, ASP.NET Core host, React client, test projects, canonical scripts, CI,
SQLite local configuration, PostgreSQL development configuration, and a minimal end-to-end health
path. Do not introduce knowledge-domain placeholders or empty database migrations.

Exit criteria are retained in the archived
[Milestone 0 foundation plan](../archive/milestone-0-foundation-plan.md).

## Milestone 1 — First vertical slice

Approved scope, sequencing, and exit evidence are in the
[Milestone 1 Article plan](../archive/milestone-1-article-plan.md), for
[parent issue #5](https://github.com/am-space/knowledge-management/issues/5).

### Outcome

A user can start the local application, enter an automatically created personal workspace, create an
article, edit its Markdown, save an immutable revision, and reopen it from the knowledge tree.

### Features

- Automatically create a local owner identity and personal workspace without requiring login.
- Introduce the first `Article` knowledge-node type.
- Create, read, and update an article through one application service.
- Store initial and subsequent content as immutable revisions.
- Keep the node's current-revision pointer transactionally consistent.
- Expose the workflow through HTTP.
- Render a minimal MUI application shell, knowledge tree, Markdown source editor, and preview.
- Detect concurrent edits through an explicit version or concurrency token.

### Exit criteria

- The complete workflow passes against SQLite through a browser-level or equivalent vertical test.
- Equivalent persistence semantics pass against PostgreSQL integration tests.
- A second workspace cannot read or modify the first workspace's node.
- Failed or conflicting updates do not create partial revisions.

## Milestone 2 — Reliable local navigation and workspaces

Delivered scope and exit evidence are in the
[archived Milestone 2 plan](../archive/milestone-2-navigation-workspaces-plan.md).

- List saved Articles from the server, including roots and children, without browser-local IDs.
- Create Articles at the root or beneath an existing Article and expand/collapse the tree.
- Create, list, rename, and switch personal workspaces owned by the trusted local owner.
- Preserve unsaved drafts across navigation decisions and enforce workspace isolation.
- Verify fresh-browser discovery, cleared-storage recovery, and nested navigation after reload.
- Preserve equivalent application and persistence behavior on SQLite and PostgreSQL; hosted HTTP
  access remains denied until hosted authentication is implemented.

Membership management, sharing, hierarchy moves, archive/restore, revision history UI and restoration,
relations, and search are excluded.

## Deferred knowledge-core scope — schedule after Milestone 2

The following scope is retained in backlog without implementation issues or a new milestone
commitment. Shape its delivery boundary before starting it; Milestone 3 surfaces that depend on these
capabilities cannot be completed until the relevant core behavior is delivered.

- Hierarchy moves and ancestor listing; reject self-parenting, cycles, and cross-workspace parents.
- Archive and restore Articles; reject edits to archived nodes and define archived-tree behavior.
- List and view historical revisions with author, source, timestamp, and version metadata.
- Restore historical content by appending a new revision.
- Define audit/version semantics before shipping moves, status transitions, or relation changes.
- Create/remove and list incoming/outgoing `relates_to`, `depends_on`, and `supersedes` relations;
  reject invalid, duplicate, inappropriate self-, and cross-workspace relations.
- Display related knowledge in a contextual panel.
- Search titles and Markdown in the active workspace using SQLite FTS5 and PostgreSQL full-text
  search, with explicit archive filtering, exact revision identity, excerpts, stable metadata, and
  deterministic ordering for equal ranks.
- Verify these behaviors on both providers, expose usable HTTP and basic web workflows with exact
  contract tests, and cover loading, empty, error, authorization, and conflict states.

Membership management and owner/editor/viewer authorization remain in Milestone 4. Local workspace
ownership in Milestone 2 does not introduce sharing, invitations, or hosted authentication.

## Milestone 3 — Human and agent surfaces

These surfaces build on delivered core operations. Basic HTTP and web workflows ship with each
core feature; this milestone completes the richer experience, agent access, and portability.

### Web workspace

- Workspace selector and searchable knowledge tree.
- Markdown editor and preview.
- Context panel for relations, dependencies, status, and revision information.
- Revision history and basic content comparison.
- Search dialog with keyboard navigation.
- Responsive layout and accessible light and dark themes.

Select the Markdown editor only after testing exact Markdown round trips and large-document behavior.
An interactive graph view is not required for this milestone.

### HTTP API

- Workspace operations.
- Node creation, reading, editing, moving, archiving, and restoring.
- Revision history and restoration.
- Relation management.
- Keyword search and context retrieval.
- Stable validation, concurrency, authorization, and error semantics.

### MCP surface

Initial tools:

```text
create_knowledge
get_knowledge
update_knowledge
search_knowledge
get_context
link_knowledge
get_related_knowledge
get_history
```

- Delegate every tool to the same application services used by HTTP.
- Treat tool names, descriptions, argument schemas, and result shapes as external contracts.
- Derive workspace scope from authenticated host context, never from an untrusted model-supplied
  database path or tenant identity.

### Portability

- Export a workspace to a documented, versioned portable format.
- Import into an empty or selected workspace with explicit conflict behavior.
- Preserve stable IDs and revision history where safe and supported.
- Do not imply that export/import provides bidirectional synchronization.

### Exit criteria

- Representative human workflows pass through the web application.
- Equivalent agent workflows pass through MCP.
- HTTP and MCP operations produce the same domain results and authorization decisions.
- Export/import round trips representative workspace data without losing revision or relation
  integrity.

## Milestone 4 — Node levels, statuses, and traceability

### Outcome

Every node states what it is and whether it is accepted, and requirements trace to goals and
scenarios through structure instead of prose.

### Features

- Node level as an attribute independent of the tree: scenario, goal, requirement, decision,
  specification, question, rule, or none.
- Human-set statuses per level, such as proposed, accepted, rejected, replaced, and withdrawn,
  with audit; the system never changes a status.
- The `refines` relation from [ADR-0010](../adr/0010-closed-relation-type-set.md), with endpoints
  validated by level: goal → scenario, requirement → goal.
- A one-line summary per node for compact agent context.
- Revision provenance: manual edit, MCP, import, intake, or restore.
- HTTP, MCP, web, and portable-export support for the new fields as additive contract changes.

### Exit criteria

- Levels, statuses, and `refines` behave identically on SQLite and PostgreSQL and through HTTP and
  MCP.
- A requirement base can replace textual "refines" fields with relations and query unrefined
  requirements and goals.
- Export and import round-trip levels, statuses, summaries, and provenance.

## Milestone 5 — Change signals and the output layer

### Outcome

A change visibly marks what depends on it, and derived material shows when it is stale.

### Features

- Revision change kinds: editorial, refinement, and refutation.
- Computed marks that never change status or content: check basis, quarantine, review, replaced,
  and stale.
- Deterministic propagation: `depends_on` by change kind, `refines` when the target is rejected,
  replaced, or withdrawn, and `supersedes` to the replaced node's descendants.
- Deterministic impact traversal and a workspace integrity report.
- The layer attribute from [ADR-0011](../adr/0011-knowledge-layers-as-node-attribute.md) with
  `core` and `output`: an own output tree, a build composition per output revision, stale and
  "basis not recorded" marks, and output built from a core node or its descendants listed on that
  node.
- Core → output relations limited to `relates_to`; context, child listings, and default search
  stay within core.

### Exit criteria

- Changing a node marks exactly the dependents defined by the relation rules, on both providers.
- An output built from a composition becomes stale when a composed revision is superseded, and is
  fresh again after a rebuild.
- Marks, compositions, and layers are exposed through HTTP and MCP and round-trip through export.

## Milestone 6 — Input layer and tracked sources

### Outcome

Accepted knowledge rests on immutable input with recorded provenance, and an existing Markdown and
git knowledge base can be brought in through intake.

### Features

- The `input` layer and kinds from [ADR-0012](../adr/0012-input-material.md): snapshot, record, run
  result, and frozen output; records editable until sealed.
- Sources with type, address, path filter, storage mode, and extraction setting.
- Deliberate snapshots: idempotent by source, locator, and content hash; a newer snapshot of the
  same locator supersedes the previous one and marks core nodes resting on it with check basis.
- Storage modes `inline`, `file_store`, and `reference` (git repository, commit, path, and blob
  hash), with an "original unavailable" state.
- The `basis` relation (core → input) and extracted text as a rebuildable search representation.
- Freezing used output into input.
- Agent-facing operations an intake analyzer needs to create snapshots and records; the analyzer
  itself is a client designed separately.

### Exit criteria

- A pilot intake of a git-based Markdown knowledge base produces snapshots without copying the
  repository, and core nodes can rest on them through `basis`.
- Re-running intake for unchanged material creates nothing; a relevant change produces a
  superseding snapshot and check-basis marks.
- Input, sources, and compositions survive export and import with the file store included.

## Milestone 7 — Change review and node rules (after the MVP)

- Session change sets that group agent edits to core.
- Per-change review and approval based on authority.
- Rules attached to nodes and inherited along the tree, delivered to agents with context.

## Milestone 8 — Hosted multi-user profile (after the MVP)

- Select and implement the authentication approach.
- Add account lifecycle and authenticated principals.
- Manage memberships and owner, editor, and viewer authorization.
- Run the production profile with PostgreSQL and Docker.
- Prove cross-user and cross-workspace isolation through integration and end-to-end tests.
- Add operational health checks, migration execution, backup guidance, and deployment documentation.
- Audit security-sensitive membership, export, and administrative operations.

PostgreSQL row-level security remains a separate decision. Application authorization and
workspace-scoped persistence queries are required regardless of whether RLS is later adopted.

## Cross-cutting acceptance requirements

- IDs and timestamps have one documented representation across persistence, HTTP, MCP, export, and
  the frontend.
- Cancellation and async behavior flow through database, filesystem, network, and AI boundaries.
- Sensitive data and stored knowledge are excluded or redacted from diagnostic logs.
- Database constraints reinforce workspace and graph invariants.
- Migrations are generated and tested separately for PostgreSQL and SQLite where provider behavior
  differs.
- Every external contract change is additive or explicitly documented as breaking.
- Living documentation is updated with the behavior it describes.

## Explicitly deferred from the MVP

- Embeddings and vector similarity.
- Local vector storage.
- AI semantic consistency analysis.
- Automatic AI-generated updates.
- Advanced impact analysis beyond deterministic graph traversal.
- Interactive graph visualization.
- WYSIWYG editing and Markdown/rich-text round-trip conversion.
- Organizations, invitations, billing, and enterprise policy.
- Real-time collaborative editing.
- PostgreSQL row-level security.
- Local/server synchronization and offline collaboration.
- Relation types beyond the closed set of [ADR-0010](../adr/0010-closed-relation-type-set.md),
  and user-defined relation types.
- The hosted multi-user profile, change review, and node rules (Milestones 7 and 8).
- Publication references for output published to external systems.
- Binary output material such as images and rendered pages.

## Decisions required before affected milestones

- Node levels, per-level statuses, and status transitions before Milestone 4.
- Revision change kinds and mark semantics before Milestone 5.
- A consistency issue model before contradictions are recorded.
- File store layout, source registration, and the intake analyzer contract before Milestone 6.
- Authentication provider and account lifecycle before Milestone 8.
- Audit/version semantics before deferred hierarchy moves, status transitions, and relation changes.
- Markdown editor dependency before the complete Milestone 3 editor experience.
- Import conflict and trust model before portability ships.
- Whether local semantic search is valuable enough to select a vector implementation after the MVP.

## Definition of MVP done

The MVP is complete when Milestones 0 through 6 and the deferred knowledge-core scope meet their exit
criteria, the knowledge model is usable through the local SQLite profile with equivalent behavior
verified on PostgreSQL, core human and MCP workflows are verified, an existing personal knowledge
base can be brought in through intake, documentation reflects the resulting behavior, and deferred
AI/vector/synchronization features are not required for normal knowledge work. Milestones 7 and 8
follow the MVP.

