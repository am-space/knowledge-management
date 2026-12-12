# ADR-0011: Knowledge layers as an immutable node attribute with layer extensions

- **Status:** Proposed
- **Date:** 2026-12-10
- **Deciders:** Project maintainers

## Context

The knowledge model distinguishes three layers with different rules:

- **Core** is accepted knowledge organized in a subject tree. Living nodes receive new revisions;
  decisions and other accepted nodes will follow approval lifecycles.
- **Input** is material stored as received: external documents and facts, snapshots taken from
  tracked sources, session records, and test-run results. Input never changes once it is
  sealed; a correction or a newer source version is new material. Input records its source,
  received time, and reliability, and may keep the original file.
- **Output** is material assembled from core for reading or publication, such as a summary or a
  strategy page. It may be rebuilt. When output is used — published or relied on by a session or
  decision — a frozen copy enters input.

Flows go one way: core rests on input, output rests on core and may quote input, and core never
rests on output. All three layers must share identity, relations, search, history, and export in
one workspace; splitting them into separate systems would break staleness signals and
provenance.

Today every node is an Article in the core tree. [ADR-0010](0010-closed-relation-type-set.md)
defines `basis` (core → input), which needs a layer to validate against, and records derivation
as a build composition stored with the derived material rather than as relations. Source
tracking and intake need a place for source identity, version, and content hashes. This decision
must be made before the input layer and intake ship.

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
| Parent | Subject tree as today | None; grouped by source, then by path for snapshots or by date for records and run results | Own output tree: another output node or none, organized by purpose and channel |
| Revisions | Living; new revision per accepted change | Exactly one revision once sealed; update and content restore are rejected (records may be revised until sealed, see ADR-0012) | New revision per rebuild or edit |
| Correction | New revision | New input node that supersedes the previous one | New revision, or rebuild |
| Archive | As today | Allowed for visibility; never deletes or edits | As today |
| Extension record | None now | Kind, source, locator, source version, storage mode, received time, reliability, content hashes (ADR-0012) | Build composition of the current revision |

### Output placement and build composition

An output node answers two separate questions, and each has its own place:

- **Where a reader finds it** is the parent in the output layer's own tree. An output node's
  parent is another output node or none; it is never a core or input node, and a core node never
  has an output child. Output is organized by purpose and channel — publications, reviews, a
  video series — which rarely matches the subject structure of core. Output that only groups
  other output, such as a channel folder, is an output node without a composition. Moving output
  changes only where it is shown, never its staleness.
- **What it was built from** is the build composition: a list of node and exact revision pairs,
  recorded with each output revision together with the time and producer of the build. Producers
  — typically agents — already know which revisions they read, so recording them adds no manual
  work.

Composition entries reference core or input nodes in the same workspace and are immutable with
their output revision. The output is **stale** when any recorded revision is no longer its node's
current revision, or when a recorded node is archived or superseded. The reverse question "which
output uses this node" is answered by an index derived from compositions; it is a rebuildable
projection, not stored relations. An output revision without a composition is marked **basis not
recorded** instead of being treated as fresh. There is no coarse fallback such as tracking a whole
subtree.

### Relations by layer

In addition to [ADR-0010](0010-closed-relation-type-set.md):

- A relation from a core node to an output node is rejected for every type except `relates_to`.
  Navigation links are allowed; reliance is not.
- `depends_on` and `refines` connect core nodes. A core statement rests on input only through
  `basis`.
- `basis` requires a core source and an input target.
- An input node can be the source only of `supersedes` to an earlier input node from the same
  source, and of `relates_to`. Input does not depend on anything.
- Output rests on other material only through its build composition.

Freezing output into input creates a new input node whose content is the exact output revision and
whose extension record names that output node, revision, and composition. The output node stays
output.

### Reads

Each layer has its own view: the core subject tree, the output tree, and input grouped by source,
then by path or date. A core node's view also lists the output built
from it or from its descendants, computed from the composition index; the core node stores no
reference to that output. Context and child listings stay within one layer, so an agent reading
core context never receives output as accepted knowledge. Search defaults to core, returns each
match's layer, and accepts a layer filter that includes output and input. MCP results carry the
layer, and tool arguments may filter by it.

## Consequences

- One identity and relation model serves all layers, so `basis`, staleness, and search work
  across layers without unions or polymorphic endpoints.
- Derived material stays out of the relation graph however many nodes it uses, while staleness
  remains revision-exact.
- Layer invariants are enforced in the application services and backed by database checks where
  providers allow: a null parent for input, a parent of the same layer for core and output, an extension record only for
  its layer, and no new revision for a sealed input node.
- The build composition needs its own table keyed by output revision, with composite foreign keys
  that keep referenced nodes and revisions in the same workspace, and an index by referenced node
  for the reverse lookup.
- HTTP and MCP representations gain an additive `layer` field. Creating input or output nodes
  through the generic create operation requires an explicit layer; omitting it keeps creating
  core Articles. Writing output accepts an optional composition.
- The portable export format adds the layer, extension records, and compositions in a new format
  version, remapping node and revision IDs. Import of earlier versions treats all nodes as `core`.
- Input kinds, sealing, storage of originals, and extracted content are decided in
  [ADR-0012](0012-input-material.md).
- Workspaces that imitate layers with tree roots, such as a root named for inputs, need a
  one-time conversion once the input layer ships.
- Source registration and the intake analyzer remain separate design work. This decision fixes
  only where per-snapshot data lives.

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
- **Output in the core tree, placed by the subject it answers.** Readers find a summary next to
  its topic, but context and child listings would mix derived material with accepted knowledge,
  and output organized by channel, such as a video series or a banner, has no natural subject.
  Output built from several branches would also need a placement rule.
- **Output without any tree.** Keeps core pure, but readers could reach output only through search
  or the composition index, although output is the material written to be read.
- **A stored topic reference on each output.** Duplicates what the composition index already
  computes and goes stale when the composition changes.
- **Derivation edges or a subtree link instead of a composition.** Covered in ADR-0010: per-source
  edges flood the graph, and a subtree link marks output stale for changes it never used.

## Related documentation

- [ADR-0008: Article structure and relation audit](0008-article-structure-and-relation-audit.md)
- [ADR-0010: Closed set of typed relations](0010-closed-relation-type-set.md)
- [ADR-0009: Versioned workspace portability](0009-versioned-workspace-portability.md)
- [Conceptual database schema](../database-schema.md)
