# ADR-0010: Closed set of typed relations with defined change signals

- **Status:** Proposed
- **Date:** 2026-12-10
- **Deciders:** Project maintainers

## Context

[ADR-0008](0008-article-structure-and-relation-audit.md) shipped three relation types:
`relates_to`, `depends_on`, and `supersedes`. They support navigation and acyclic dependency and
replacement chains, but they do not carry the meaning that later work needs:

- Requirement traceability needs to state that a goal refines a scenario and a requirement
  refines a goal. Today this lives in Markdown text on one side of the pair.
- Staleness signals need to know which exact source revision a derived material was built from.
  A relation that ignores endpoint revisions cannot tell whether the source changed afterwards.
- The knowledge model separates accepted core knowledge from immutable input material. A core
  statement about the outside world must point at the input material it rests on.
- Doubt must propagate along dependencies, not along the tree, and different relation types must
  produce different signals when their target changes.

The [MVP roadmap](../backlog/knowledge-core-mvp-plan.md) defers "large relation taxonomies and
user-defined relation types". Without a recorded boundary, each new need would either be pushed
into `relates_to` with prose, which loses machine-readable meaning, or added ad hoc, which grows
the taxonomy the roadmap tries to avoid.

## Decision

Relation types form a **closed, product-defined set**. Each type has a fixed meaning, direction,
cycle rule, target kind, and the signal its source receives when the target changes. Workspaces
and users cannot define relation types. Adding or changing a type requires a new ADR.

The parent link remains the hierarchy defined in ADR-0008 and is not a relation type.

| Type | Meaning (source → target) | Direction | Cycles | Target | Signal to the source when the target changes |
| --- | --- | --- | --- | --- | --- |
| `relates_to` | See also | Symmetric | Allowed | Article | None; navigation only |
| `depends_on` | A conclusion rests on a statement | Directed | Forbidden | Article; later a section | Depends on the target revision's change kind: none, "check basis", or quarantine |
| `refines` | A goal refines a scenario; a requirement refines a goal | Directed | Forbidden | Article | When the target is rejected, replaced, or withdrawn, the source is queued for review |
| `derived_from` | Derived material was built from a source | Directed | Not checked | Exact revision of an Article | "Stale" when the target gets a newer current revision |
| `supersedes` | New material replaces old | Directed | Forbidden | Article; later a section | The target is marked replaced; its descendants are queued for review |
| `basis` | A core statement rests on input material | Directed, core → input | Not applicable | Input material | None while input stays immutable; a new version of the material gives "check basis" |

Rules that apply to every type:

- Endpoints belong to the same workspace and are distinct. Duplicate live edges of the same
  type are rejected. Archive visibility, audit, and removal follow ADR-0008.
- Cycle checks run per type over that type's live and retained edges. A path that mixes types is
  not a cycle.
- `derived_from` is the only type that records a target revision. Its edge stores the target
  Article and the exact revision ID that was current when the derived material was produced. This
  extends ADR-0008, where endpoint revisions play no part in relation writes, for this type only.
- A signal is a computed mark on the source. It never changes the source's status or content.
  This ADR defines the meaning of signals; computing and displaying them is separate delivery
  work.
- Section targets are an additive extension for the types marked "later a section". They need
  stable section identifiers and are outside this decision's first delivery.

Delivery order:

1. `refines` and `derived_from` ship with node levels and statuses, which validate `refines`
   endpoints by level. Until levels exist, `refines` accepts any two Articles.
2. Signals for `depends_on`, `refines`, `derived_from`, and `supersedes` ship together with the
   computed marks.
3. `basis` ships with the input layer, because its target must be immutable input material.
4. Two kinds of `supersedes` — refuted with a reason, and an alternative with a return trigger —
   ship as an attribute of the `supersedes` edge together with decision statuses.

Explicitly not relation types:

- **Contradiction.** Two active statements that disagree are recorded as a consistency issue with
  its own resolution state, not as a symmetric edge. A separate decision will define that issue.
- **Inclusion** (a live fragment of another material embedded in a document). It requires section
  identifiers and transclusion rendering and remains deferred.

## Consequences

- Traceability, staleness, and provenance become queryable instead of living in prose. The
  requirement base can replace text fields such as "refines GOAL-001" with edges.
- The relation type enum used by HTTP, MCP `link_knowledge`, and the portable export grows
  additively. Clients must ignore unknown types they do not handle, as required by the existing
  compatibility guidance.
- `derived_from` needs a schema change: an optional target revision column that is required for
  this type and validated against the target Article in the same workspace. Export and import
  must carry and remap the revision ID.
- The roadmap deferral of large taxonomies stays in force: the set is limited to the six types
  above, and user-defined types remain out of scope.
- Signal semantics depend on revision change kinds (editorial, refinement, refutation), which
  require their own contract before signals ship.
- A consistency issue model is needed before contradictions can be recorded.

## Alternatives considered

- **User-defined relation types.** Flexible, but signals and cycle rules cannot be inferred for an
  arbitrary type, and the roadmap explicitly defers them.
- **Keep three types and express the rest in Markdown or tags.** Requires no change, but staleness
  and traceability would need text parsing and could not be enforced or computed reliably.
- **Model `refines` through the hierarchy.** A goal serves several scenarios and a requirement can
  refine several goals, while an Article has one parent. Using the tree would also mix subject
  organization with traceability.
- **Use `depends_on` for every directed need.** One type cannot distinguish "rests on a
  statement" from "was built from revision N" or "refines a goal", so it cannot emit the right
  signal.
- **Contradiction as a relation.** A symmetric edge has no place for resolution state, owner, or
  outcome, and it would stay "live" after the disagreement is resolved.

## Related documentation

- [ADR-0008: Article structure and relation audit](0008-article-structure-and-relation-audit.md)
- [Knowledge contracts: typed relations](../knowledge-contracts.md#typed-relations)
- [MVP roadmap](../backlog/knowledge-core-mvp-plan.md)
