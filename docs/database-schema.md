# Conceptual database schema

This document describes the provider-neutral relational model. Identity, personal workspaces,
Article nodes, and immutable revisions are implemented through EF Core.

## Identity and tenancy

```text
User
  └── Membership ──> Workspace
                         └── tenant-owned knowledge
```

### User

```text
Id
DisplayName
CreatedAt
```

Authentication-specific fields should be modeled only after the authentication approach is chosen.

### Workspace

```text
Id
Name
CreatedAt
CreatedBy
```

### Membership

```text
WorkspaceId
UserId
Role
JoinedAt
```

The initial roles are expected to be owner, editor, and viewer. The exact permission matrix remains
to be specified before authorization is implemented.

The agreed Milestone 2 personal-workspace surface authorizes only `Owner` memberships against the
trusted actor. It atomically creates a workspace and that membership; `CreatedBy` remains provenance.
Workspace names are mutable labels with last-committed-rename behavior, not versioned knowledge.
These workspace operations are implemented; the full hosted role matrix remains deferred. See the
[Milestone 2 contract](knowledge-contracts.md#milestone-2-workspaces-and-navigation-contract).

## Knowledge

### KnowledgeNode

```text
Id
WorkspaceId
ParentId
Type
CurrentRevisionId
Status
CreatedAt
CreatedBy
```

The node carries stable identity and current structural state. Milestone 1 Articles were created
as roots with a null `ParentId`. Scoped creation can also assign an existing Article as a parent.

The Milestone 2 contract permits `ParentId` assignment only at creation. The immutable
initial parent, node `CreatedBy`, and node `CreatedAt` attribute that structural choice; parent
assignment commits with revision 1 and the current pointer. Content edits cannot change the parent.
Existing roots retain their null parent and original provenance. The existing composite parent
foreign key and self-parent check reinforce workspace and identity constraints. The application
verifies that the parent is an active Article with a committed current revision in the same
workspace. The `(WorkspaceId, ParentId, CreatedAt, Id)` index supports listing roots and direct
children in creation order. The CLI-generated migration replaces the shorter parent index
without changing stored Article or revision rows. Future moves require an explicit history design.
See [ADR-0005](adr/0005-authorized-workspace-routes-and-initial-hierarchy.md).

### KnowledgeRevision

```text
Id
WorkspaceId
NodeId
Version
Title
ContentMarkdown
Source
CreatedAt
CreatedBy
```

Revisions are immutable. `Version` is a positive integer beginning at 1 and increasing by exactly
one for each node. `(NodeId, Version)` must be unique. An update supplies the expected current
version; inserting the next revision and conditionally moving the current-revision pointer occur in
one transaction. A conflict or other rejected update commits neither change. See
[Knowledge application and HTTP contracts](knowledge-contracts.md) and
[ADR-0004](adr/0004-explicit-revision-version-and-trusted-workspace-context.md).

`Source` is reserved for the later provenance contract and is not stored by the Milestone 1 schema.
The implemented current-revision foreign key includes `(WorkspaceId, NodeId, Id)`, preventing a
node from pointing at another node's revision. `CurrentRevisionId` is nullable only as a relational
staging mechanism needed to insert the mutually referencing node and initial revision; persistence
sets it within the same transaction before commit.

### KnowledgeRelation

```text
Id
WorkspaceId
SourceNodeId
TargetNodeId
Type
CreatedAt
CreatedBy
```

Both endpoints must belong to the same workspace. Relation uniqueness, allowed self-relations, and
whether relation changes are versioned or audited remain explicit pre-implementation decisions.

## Derived and consistency data

Future records include embeddings, change sets, consistency reports, and consistency issues. Every
derived artifact must include the source revision identity and workspace scope needed to reject stale
or cross-workspace results.

## Provider behavior and planned capabilities

| Capability | PostgreSQL server | SQLite local |
| --- | --- | --- |
| Hierarchy truth | `ParentId` | `ParentId` |
| Hierarchy optimization | Optional derived `ltree` path | Recursive CTE |
| Keyword search | PostgreSQL full-text search | FTS5 |
| Vector search | `pgvector` | Unavailable until explicitly implemented |
| Tenant isolation | Application checks; possible future RLS | Application checks in a single-process profile |
| Migrations | `PostgreSqlKnowledgeDbContext` history | `SqliteKnowledgeDbContext` history |

Ancestor and recursive traversal, relations, and vector search remain planned.
Migration tests upgrade both providers from the Milestone 1 schema. They verify that the original
owner can select the same workspace and discover the same Article as a root, with the original
revision history, exact Markdown, and current pointer. They also reject model drift and exercise
parent, revision, and current-pointer constraints. Application queries carry explicit workspace
predicates for read authorization. See [testing](testing.md#executable-evidence).

Database constraints and indexes must reinforce domain invariants on both providers. PostgreSQL must
not be reduced to SQLite's lowest common denominator.

## Article search projections

The provider migrations populate `ArticleSearch` from existing current Article revisions. SQLite
uses FTS5 with the Unicode tokenizer and indexed workspace and node IDs. PostgreSQL stores a
`tsvector` built with the simple dictionary and uses a GIN index. If a body exceeds PostgreSQL's
vector size limit, PostgreSQL indexes its set of lexemes alongside the title vector. SQLite updates
search documents through node triggers, and PostgreSQL uses a node trigger and cascading deletion.
A current pointer change and the corresponding index update share one database transaction. Search
filters archived Articles by live node status.

Search queries require an explicit workspace predicate and join the projection to the live node and
its exact current revision. Old revisions remain readable under the
[revision contract](knowledge-contracts.md#workspace-article-search). These derived database objects
are installed by the provider migrations. A SQLite migration that rebuilds `KnowledgeNodes` must
recreate its search triggers as part of the migration.

See [ADR-0007](adr/0007-transactional-current-article-search.md) and the
[SQLite FTS5](https://www.sqlite.org/fts5.html) and
[PostgreSQL full-text search](https://www.postgresql.org/docs/18/textsearch-tables.html) references.
