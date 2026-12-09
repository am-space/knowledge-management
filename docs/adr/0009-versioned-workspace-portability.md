# ADR-0009: Versioned workspace portability

- **Status:** Accepted
- **Date:** 2026-12-08
- **Deciders:** Project maintainers

## Context

The local profile needs a way to move project knowledge between installations. A workspace contains
immutable revisions, current pointers, hierarchy and archive state, and typed relation history.
Copies of Markdown alone cannot reconstruct these relationships. The portable representation also
needs a boundary around accounts and server-managed data.

## Decision

Use a versioned JSON document for a single owner-authorized workspace. Export workspace metadata,
Articles and revisions, audited structure changes, and relation creation and removal history from
one database snapshot. Explicit field projection defines the public format. Keep memberships,
user profiles, credentials, settings, and derived indexes outside that boundary.

Local import targets an empty, owner-selected destination and applies the complete document in one
transaction. Preserve free Article, revision, and relation IDs and remap colliding IDs and their
structural references. Preserve the source authorship distinctions with new provenance-only user
identities. Workspace ownership and metadata come from the destination. Rebuild derived data from
the imported records.

## Consequences

- The document is readable independently of the persistence provider and includes the information
  required to rebuild the ordinary and recovery views of the workspace.
- Exact Markdown keeps links as written. If a collision requires remapping an ID embedded in
  Markdown, the stored link text still contains the original ID.
- A repeat into the same workspace after a successful nonempty import conflicts. A failed import
  leaves the workspace available for a retry.
- The export is held in memory while it is assembled. Large-workspace streaming or asynchronous
  export may need a separate design if measurements justify it.
- A hosted multi-user import needs a reviewed identity policy before enabling cross-tenant ID
  collision checks. Synchronization needs separate change tracking and conflict rules.

## Alternatives considered

- A native database dump couples portability to one provider and exposes unrelated workspaces and
  installation data.
- One Markdown file per Article omits durable references and revision metadata unless accompanied
  by a separate format for that data.
- Merging into a populated workspace would require identity matching, revision reconciliation, and
  hierarchy and relation conflict policies beyond the initial copy workflow.

## Related documentation

- [Workspace portability format and download procedure](../workspace-portability.md)
- [Export issue #46](https://github.com/am-space/knowledge-management/issues/46)
- [Import issue #47](https://github.com/am-space/knowledge-management/issues/47)
