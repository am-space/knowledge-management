# ADR-0011: Knowledge layers as an immutable node attribute with layer extensions

- **Status:** Proposed
- **Date:** 2026-12-10
- **Deciders:** Project maintainers

## Context

The knowledge model distinguishes three layers with different rules:

- **Core** is accepted knowledge organized in a subject tree. Living nodes receive new revisions;
  decisions and other accepted nodes will follow approval lifecycles.
- **Input** is material stored as received: external documents and facts, snapshots taken from
  tracked sources, session records, and test-run results. Input never changes after it is
  written; a correction or a newer source version is new material. Input records its source,
  received time, and reliability, and may keep the original file. It is ordered as a stream by
  date and source and does not live in the subject tree.
- **Output** is material assembled from core for reading or publication. It may be rebuilt. When
  output is used — published or relied on by a session or decision — a frozen copy enters input.

Flows go one way: core rests on input, output rests on core and may quote input, and core never
rests on output. All three layers must share identity, relations, search, history, and export in
one workspace; splitting them into separate systems would break staleness signals and
provenance.

Today every node is an Article in the core tree. [ADR-0010](0010-closed-relation-type-set.md)
defines `basis` (core → input) and `derived_from` (to an exact revision), which need a layer to
validate against. Source tracking and intake need a place for source identity, version, and
content hashes. This decision must be made before the input layer and intake ship.

## Decision

**Layer is an immutable attribute of every knowledge node**, set at creation to `core`, `input`,
or `output`. Identity, workspace ownership, revisions, relations, archive, search, history, audit,
and export remain shared by all nodes. Layer-specific data lives in **one-to-one extension
records** keyed by the node, not in separate aggregates.

Layer, node type (`Article` and later types), and requirement level are independent attributes.
Existing nodes become `core` nodes; the migration does not change their identities or content.

Rules by layer:

| Concern | Core | Input | Output |
| --- | --- | --- | --- |
| Parent | Subject tree as today | None; listed as a stream by received time and source | None; listed by what it is derived from |
| Revisions | Living; new revision per accepted change | Exactly one revision; update and content restore are rejected | Revisions while a draft |
| Correction | New revision | New input node that supersedes the previous one | New revision, or rebuild |
| Archive | As today | Allowed for visibility; never deletes or edits | As today |
| Extension record | None now | Source reference, source version, received time, reliability, content hashes, optional attachment reference | Optional production record (what was used and how) |

Relation rules by layer, in addition to [ADR-0010](0010-closed-relation-type-set.md):

- A relation from a core node to an output node is rejected for every type except `relates_to`.
  Navigation links are allowed; reliance is not.
- `depends_on` and `refines` connect core nodes. A core statement rests on input only through
  `basis`.
- `basis` requires a core source and an input target.
- `derived_from` requires an output source; its target is a revision of a core or input node.
- An input node can be the source only of `supersedes` to an earlier input node from the same
  source, and of `relates_to`. Input does not depend on anything.

Freezing output into input creates a new input node whose content is the exact output revision
and whose extension record names that output node and revision. The output node stays output.

Default reads stay compatible: tree listings show core only, as they do now. Search covers all
layers in the workspace, returns each match's layer, and accepts a layer filter. MCP results carry
the layer, and tool arguments may filter by it.

## Consequences

- One identity and relation model serves all layers, so `basis`, `derived_from`, staleness, and
  search work across layers without unions or polymorphic endpoints.
- Layer invariants are enforced in the application services and backed by database checks where
  providers allow: a null parent unless the layer is `core`, an extension record only for its
  layer, and no second revision for an input node.
- HTTP and MCP representations gain an additive `layer` field. Creating input or output nodes
  through the generic create operation requires an explicit layer; omitting it keeps creating
  core Articles.
- The portable export format adds the layer and extension records in a new format version.
  Import of earlier versions treats all nodes as `core`.
- Attachments for input material need a storage decision — database blobs or a workspace file
  store with content addressing — before original files can be kept.
- Workspaces that imitate layers with tree roots, such as a root named for inputs, need a
  one-time conversion once the input layer ships.
- Source registration, intake runs, and their reports remain separate design work. This decision
  fixes only where their per-snapshot data lives.

## Alternatives considered

- **Three aggregates with a shared relation table.** Gives each layer a clean type, but every
  operation — search, history, archive, export, MCP tools, relation validation — would need
  three variants or polymorphic endpoints. The shared behavior outweighs the differences.
- **Separate stores or systems per layer.** Breaks cross-layer relations, search, and staleness
  signals, which are the reason for the model.
- **Layers as tree roots or branches.** Needs no schema change and is how current workspaces
  imitate layers, but nothing enforces immutability or one-way flows, and input would be forced
  into the subject tree.
- **A mutable layer attribute.** Promoting output to core or input in place would rewrite history
  and break the rule that core never rests on output. Freezing creates new material instead.
- **Input metadata as columns on the node.** Simpler queries, but adds nullable columns that are
  meaningless for most nodes and grows with each source type.

## Related documentation

- [ADR-0008: Article structure and relation audit](0008-article-structure-and-relation-audit.md)
- [ADR-0010: Closed set of typed relations](0010-closed-relation-type-set.md)
- [Conceptual database schema](../database-schema.md)
- [ADR-0009: Versioned workspace portability](0009-versioned-workspace-portability.md)
