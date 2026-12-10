# Documentation

This index separates living system documentation, accepted decisions, proposed work, and historical
material.

## Current direction

| Document | Purpose |
| --- | --- |
| [`architecture.md`](architecture.md) | Runtime profiles, module boundaries, and dependency direction |
| [`database-schema.md`](database-schema.md) | Conceptual relational model and provider constraints |
| [`knowledge-contracts.md`](knowledge-contracts.md) | Knowledge application inputs, results, HTTP shapes, and errors |
| [`mcp.md`](mcp.md) | Local MCP client setup, trusted workspace selection, and Article tool schemas |
| [`local-mode.md`](local-mode.md) | SQLite local profile, capabilities, and limitations |
| [`workspace-portability.md`](workspace-portability.md) | Workspace export and import procedures, versioned JSON format, and conflict rules |
| [`frontend.md`](frontend.md) | React and Material UI client direction |
| [`testing.md`](testing.md) | Executable coverage, verification commands, and remaining test boundaries |
| [`work-tracking.md`](work-tracking.md) | Milestone organization, parent outcome decomposition, delivery issues, and plan lifecycle |

## Architecture decision records

- [`ADR-0001`](adr/0001-feature-oriented-modular-monolith.md) — feature-oriented modular monolith
- [`ADR-0002`](adr/0002-postgresql-server-and-sqlite-local-profiles.md) — PostgreSQL server and SQLite local profiles
- [`ADR-0003`](adr/0003-react-and-material-ui-web-client.md) — React and Material UI web client
- [`ADR-0004`](adr/0004-explicit-revision-version-and-trusted-workspace-context.md) — explicit revision version and trusted workspace context
- [`ADR-0005`](adr/0005-authorized-workspace-routes-and-initial-hierarchy.md) — authorized workspace routes and initial hierarchy provenance
- [`ADR-0006`](adr/0006-local-mcp-streamable-http.md) — loopback MCP and host-selected workspace scope
- [`ADR-0007`](adr/0007-transactional-current-article-search.md) — transactional search of current Article revisions
- [`ADR-0008`](adr/0008-article-structure-and-relation-audit.md) — Article structure versions, archive visibility, and relation audit
- [`ADR-0009`](adr/0009-versioned-workspace-portability.md) — versioned workspace export and import identity rules
- [`ADR-0010`](adr/0010-closed-relation-type-set.md) — closed set of typed relations with defined change signals (proposed)
- [`ADR-0011`](adr/0011-knowledge-layers-as-node-attribute.md) — knowledge layers as an immutable node attribute with layer extensions (proposed)
- [`ADR-0012`](adr/0012-input-material.md) — input material kinds, sealing, storage modes, and deliberate snapshots (proposed)

Start new decisions from [`adr/template.md`](adr/template.md).

## Backlog plans

- [`knowledge-core-mvp-plan.md`](backlog/knowledge-core-mvp-plan.md) — roadmap from executable
  foundation through the local and hosted Knowledge Core MVP

## Plans and history

- [`backlog/`](backlog/README.md) contains shaped multi-issue work without an implementation
  commitment.
- [`archive/`](archive/README.md) contains completed or superseded plans retained for context.
- [`milestone-0-foundation-plan.md`](archive/milestone-0-foundation-plan.md) — completed executable
  foundation, retained as history
- The root [`knowledge-management-system-design.md`](../knowledge-management-system-design.md) is the
  original design proposal. Accepted ADRs and the living reference documents above take precedence
  if the proposal becomes outdated.

- [`milestone-1-article-plan.md`](archive/milestone-1-article-plan.md) — verified local revisioned
  Article workflow, parent exit evidence, and completion record
- [`milestone-2-navigation-workspaces-plan.md`](archive/milestone-2-navigation-workspaces-plan.md) —
  verified server-backed Article navigation, workspace isolation, and upgrade compatibility
- [`milestone-3-human-agent-surfaces-plan.md`](archive/milestone-3-human-agent-surfaces-plan.md) —
  verified local human and agent workflows, provider contracts, and workspace portability
