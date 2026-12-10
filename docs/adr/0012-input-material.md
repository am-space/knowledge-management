# ADR-0012: Input material kinds, sealing, storage modes, and deliberate snapshots

- **Status:** Proposed
- **Date:** 2026-12-10
- **Deciders:** Project maintainers

## Context

[ADR-0011](0011-knowledge-layers-as-node-attribute.md) makes input a layer of immutable nodes
with a per-node extension record, and leaves open what kinds of input exist, where their content
lives, how they are grouped, and when a new snapshot of a changing source is taken.

Input arrives in different shapes. Session records and facts stated by a person are short text
written over a period of time. Tracked sources such as git repositories and web pages change
independently of the workspace; a repository can be far larger than anything worth copying into
the database. Binary documents such as PDFs and images cannot be searched directly. Test runs
produce results once.

Mirroring every version of every tracked source would turn the database into a second version
control system: most source changes never affect accepted knowledge, yet each would add input
nodes, storage, and noise. Core needs only the versions its statements rest on.

## Decision

### Kinds

Every input node has an immutable kind, recorded in its extension record:

| Kind | Origin | Sealed |
| --- | --- | --- |
| `snapshot` | A version of material from a tracked source, such as a git path or a URL | At creation |
| `record` | Text written into the workspace: a session record, a fact stated by a person or agent | Explicitly on close, or automatically when the first `basis` relation targets it |
| `run_result` | The outcome of a test or CI run | At creation |
| `frozen_output` | An exact output revision that was used (ADR-0011) | At creation |

A sealed input node accepts no new revisions; a correction is a new input node that supersedes
it. An unsealed `record` accepts new revisions like a core node. This refines ADR-0011's rule of
exactly one revision: the rule applies to every input node from the moment it is sealed.

### Deliberate snapshots

A snapshot is created **only when core needs that version**: when a core node is to rest on it
through `basis`, or when intake finds a change in the source that affects core. The database does
not mirror sources and does not record versions that nobody relies on.

Detecting new source versions, deciding whether a change affects core, and remembering which
source version was last analyzed are responsibilities of the **intake analyzer**, a client of the
workspace such as an agent or a scheduled process. They are designed separately and are not part
of the database.

For the database:

- Creating a snapshot whose source, locator, and content hash match an existing snapshot returns
  the existing node, so retries and repeated intake are idempotent.
- A new snapshot of the same source and locator supersedes the previous one through `supersedes`.
  Core nodes whose `basis` targets the superseded snapshot receive "check basis", unless the same
  change set already revised them.
- A core node resting on an older snapshot is not stale by itself. The source moving on is
  meaningful only once the analyzer records a newer snapshot.

### Sources and grouping

Every input node has a source. For snapshots and run results it is a registered source: a
repository, a site, a CI pipeline. For records it is the author or channel: a session, a person,
an agent. Input is grouped by source, then by locator — path or URL — for snapshots, and by date
for records and run results.

### Storage modes

Each source declares how originals are stored. Records are always stored in the database.

| Mode | Typical use | Original | In the database |
| --- | --- | --- | --- |
| `inline` | Records, small text, pages taken by URL | Revision content | Everything |
| `file_store` | Binary documents: PDFs, images, audio | Bytes in a workspace file store addressed by content hash | Metadata and extracted content |
| `reference` | Git repositories, large or not | The external content-addressed store: repository, commit, path, blob hash | Metadata and, optionally, extracted content |

In `reference` mode the database stores no copy. The repository, commit, and path reproduce the
bytes, and the blob hash verifies them. If the original can no longer be retrieved — the
repository is deleted or its history rewritten — the snapshot is shown as **original
unavailable**; its metadata and extracted content remain. A source may opt into copying
originals to the file store when losing them would be unacceptable.

A source also declares which locators it admits, for example `docs/**` of a code repository, and
whether content is extracted for search.

### Metadata

The extension record always holds: kind, source, locator, display name, media type, size, content
hashes, received time, producer, sealed time, storage mode, the source version (commit or final
URL and retrieval time), and reliability.

Reliability uses three levels: `primary`, `secondary`, and `unverified`. It is an assessment, not
content: it may be revised with an audit entry and never creates a new revision.

### Extracted content

Text extracted from originals — document text, recognized text, image descriptions, chunks, and
embeddings — is a **derived representation**, stored in a separate table with the extractor and
its version. It is not input and not part of the node's revision:

- It can be rebuilt with a better extractor without creating new input or touching relations.
- Search indexes inline content and extracted text. Embeddings fit the same table; vector search
  itself remains deferred by the roadmap.
- `basis` targets the input node, that is, the original. Extracted text helps find and read it but
  is never what core rests on.
- Extracted content may be kept only for current snapshots and for snapshots that core rests on,
  and rebuilt on demand for others.

## Consequences

- Input stays small and meaningful: it holds what core rests on, not the history of every source.
- Change tracking moves to the analyzer. A missed or misjudged change leaves core resting on an
  older snapshot without a signal; this risk is accepted and addressed in the analyzer design.
- Large repositories cost one metadata row per snapshot. Their originals depend on the external
  store, which the "original unavailable" state makes visible.
- Records can be written during a session and corrected until sealed, without supersede chains
  for typos.
- The file store needs its own backup and must be included in the portable export alongside the
  database; export of `reference` snapshots carries metadata only.
- Requirements that assume automatic re-intake of every changed source version need revision to
  match deliberate snapshots.

## Alternatives considered

- **Snapshot every changed version found at intake.** Complete history, but input grows with
  every source change, most of which never affect core, and the database duplicates version
  control.
- **Store the analyzer's last-analyzed version in the database.** Convenient for the analyzer, but
  it is analyzer state, not knowledge; it belongs to the analyzer design.
- **Store all text originals in the database.** Simple and searchable, but copies whole
  repositories that git already stores immutably.
- **Store everything outside the database.** Keeps the database small, but records and metadata
  would not be searchable or transactional.
- **Extracted text as the input content.** Searchable by default, but a better extractor would
  then change immutable input or force new versions of unchanged originals.
- **Exactly one revision for every input kind.** Strict, but turns every typo in a session record
  into a supersede chain.
- **Numeric reliability.** False precision; three levels are easy to assign and to read.

## Related documentation

- [ADR-0010: Closed set of typed relations](0010-closed-relation-type-set.md)
- [ADR-0011: Knowledge layers as a node attribute](0011-knowledge-layers-as-node-attribute.md)
- [ADR-0009: Versioned workspace portability](0009-versioned-workspace-portability.md)
