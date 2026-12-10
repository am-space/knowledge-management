# Testing and verification

`scripts/setup.sh` and `scripts/verify.sh` are the canonical local and CI entry points. Setup
restores .NET packages and the EF CLI, installs both locked npm dependency sets, and downloads
Playwright's Chromium headless shell. Full verification builds the server, runs unit tests, lints,
type-checks, tests and builds the frontend, runs SQLite/PostgreSQL integration tests, and executes
the browser workflows.

```bash
scripts/setup.sh
scripts/verify.sh --all
```

Linux machines also need Chromium system libraries. Install them once when missing; CI includes
this step explicitly:

```bash
npm run install-browser --prefix tests/Knowledge.E2E.Tests -- --with-deps
```

## Verification lanes

| Mode | Coverage and prerequisites |
| --- | --- |
| `--backend` | .NET build/compiler analysis and unit tests |
| `--frontend` | ESLint, TypeScript, Vitest component tests, and Vite production build |
| `--integration` | .NET build, provider, HTTP, and local MCP tests. Requires Docker Compose or `KNOWLEDGE_TEST_POSTGRES`. |
| `--e2e` | .NET build and Chromium workflows against Vite, HTTP, MCP, and a temporary SQLite database |
| `--all` | All of the above; the full CI lane invokes this same command |

The integration lane runs `ArticleMcpTests` against loopback Kestrel using the .NET MCP client.
The browser lane runs `article-mcp.spec.js` using the TypeScript MCP client and Chromium against
the same SQLite server. The [local MCP connection instructions](mcp.md#connect-a-client) also include
a discovery check for a manually started host.

Run setup before verification. The integration lane starts the Compose PostgreSQL service unless
`KNOWLEDGE_TEST_POSTGRES` supplies an isolated test database. Tests drop and recreate that database;
never point this setting at a development or production store containing data you need.

The browser lane owns server processes on loopback ports 5081 and 5174 and fails if those ports are
already occupied. It never reuses a running development server. Each run creates a temporary SQLite
file, starts the server with the local profile, and cleans up the processes and database on exit.
Playwright's fresh browser context starts with empty storage. Workspace and Article workflows use real HTTP.
The history browser test injects a temporary history read failure to exercise retry.
Failure traces and screenshots are written under `tests/Knowledge.E2E.Tests/test-results/`, ignored
by Git, and uploaded on CI failure. They contain synthetic test data.

## Executable evidence

| Guarantee | Test suite |
| --- | --- |
| No-login local owner/workspace bootstrap and repeat initialization | `LocalWorkspaceInitializerTests`, Chromium readiness and first create |
| Create, exact Markdown preview, reopen after browser reload, edit and save | `tests/Knowledge.E2E.Tests/articles.spec.js` |
| Real conflicting writer, draft retained, canceled discard, reload, empty-body save | Same Chromium workflow, plus focused `App.test.tsx` cases |
| Workspace create/rename/switch, retained child draft, nested creation beyond the first page, and discovery after reload, storage clearing, and a fresh browser context | Second workflow in `tests/Knowledge.E2E.Tests/articles.spec.js` |
| Immutable history, revision sequence and current pointer on both providers | `ArticleServiceTests.Lifecycle_PreservesHistoryConcurrencyAndWorkspaceIsolation` |
| Stale version rejection and two competing writers commit exactly one revision | `ArticleServiceTests` lifecycle and concurrent-update tests on both providers |
| Injected create/update persistence failure and cancellation leave no partial writes | `ArticleServiceTests`, `ArticleEndpointTests`, and `KnowledgeMigrationTests` |
| Two workspaces cannot read or update each other's Articles | Application tests on both providers; HTTP tests with two persisted owners/workspaces and unchanged-data checks |
| Database rejects self-parenting and cross-workspace parent, revision, and current-pointer references | `KnowledgeNodeTests` and `KnowledgeMigrationTests` on SQLite and PostgreSQL |
| Upgrades from the Milestone 1 schema preserve owner selection, root discovery, node and revision IDs, provenance, exact Markdown, revision history, and the current pointer, with no pending model changes | `KnowledgeMigrationTests` on both providers |
| Search migration indexes pre-existing current content and excludes superseded revisions | `KnowledgeMigrationTests` on both providers |
| Scoped search for title and Markdown terms, excerpts, stable pagination, exact revision reads after edits, archive filtering, empty matches, and workspace isolation | `ArticleEndpointTests` on both providers |
| Scoped history pages in descending version order, exact revision bodies, version-checked restore, refreshed search projection, unavailable revisions, and workspace/archive isolation | `ArticleEndpointTests.RevisionRoutes_*` on both providers |
| Restore attributes the new revision to the restoring actor, competes with edits under the same version check, and rolls back an append when the current-pointer write fails | `ArticleServiceTests.RevisionRestore_*` on both providers |
| Revision history loading, pagination and retry, exact source and metadata, canceled confirmation, and stale restore with an intact draft | `src/Knowledge.Web/src/App.test.tsx` |
| Keyboard revision comparison, exact Markdown through preview and persistence for a large document, and confirmed restore after a real concurrent edit | `tests/Knowledge.E2E.Tests/article-history.spec.js` against SQLite |
| Context retry, missing and cyclic move destinations, stale move refresh, typed relation pagination and conflicts, draft-guarded related navigation, and inherited archive recovery | `src/Knowledge.Web/src/App.test.tsx` |
| Keyboard context and target selection, directed relation creation and exact removal, concurrent move, and archive and ancestor-first recovery with an intact draft | `tests/Knowledge.E2E.Tests/article-context.spec.js` against SQLite |
| Article search across content that exceeds PostgreSQL's native vector size | `ArticleEndpointTests` on PostgreSQL |
| Search dialog states, continuation retry, ignored late responses, and draft safety when opening a match | `src/Knowledge.Web/src/App.test.tsx` |
| Keyboard search and open for a nested Markdown match in the active workspace, including draft confirmation and focus | `tests/Knowledge.E2E.Tests/article-search.spec.js` against SQLite |
| HTTP success/error shapes, validation, cancellation and denied hosted context | `ArticleEndpointTests` |
| Content-bearing database failures produce safe logs and generic responses | `ArticleEndpointTests.PersistenceFailure_RedactsLogsAndResponseAndRollsBack`; middleware unit tests |
| Workspace and Article navigation races, draft safety, continuation retry, and unavailable storage | `src/Knowledge.Web/src/App.test.tsx` |
| Owner-authorized workspace create/list/get/rename, pagination ties, Viewer/Editor denial, request selection, rollback, and cancellation on both providers | `WorkspaceServiceTests` |
| Workspace HTTP shapes, validation, error privacy, legacy default compatibility, and denied hosted actor | `WorkspaceEndpointTests` |
| Workspace export preserves hierarchy, explicit status, exact revisions, structure audit, and live and removed relations, with workspace isolation, Article-only references, and a consistent view across an overlapping edit | `WorkspaceServiceTests.Export_*` on SQLite and PostgreSQL |
| Workspace export download headers, versioned JSON, exact Markdown decoding, malformed IDs, denied workspace selection, and Problem Details for missing current revisions or unsupported hierarchy references | `WorkspaceEndpointTests` |
| Owner-scoped workspace download, pending and duplicate request handling, cancellation on workspace switch, affected Article ID on export errors, and retry after malformed JSON with a successful HTTP status | `src/Knowledge.Web/src/App.test.tsx` |
| Keyboard-triggered download from the selected workspace with the server's filename, parseable versioned JSON, exact saved revisions, hierarchy and relation, and an intact editor draft | `tests/Knowledge.E2E.Tests/workspace-export.spec.js` against SQLite |
| Workspace export rejects gaps in revision history and current pointers to earlier revisions | `ArticleEndpointTests.WorkspaceExport_RejectsInvalidArticleRevisionHistory` on SQLite and PostgreSQL |
| Workspace export/import round trip preserves exact revisions, audited hierarchy, archive visibility, search, typed relations, ID remapping, and isolated provenance. Concurrent imports coordinate destination emptiness and ID allocation. Invalid files and injected current-pointer failures leave the destination empty. | `ArticleEndpointTests.WorkspaceImport_*` on SQLite and PostgreSQL |
| SQLite import restores a 33,000-revision history, including a remapped current revision, when collisions occur in different lookup batches | `ArticleEndpointTests.WorkspaceImport_SqliteRestoresLargeRevisionHistoryWithCollisionsAcrossBatches` |
| Import rejects structure history that moves an explicitly archived Article | `ArticleEndpointTests.WorkspaceImport_ValidatesDocumentAndAuthorizesDestination` on SQLite and PostgreSQL |
| Scoped Article roots and direct children, bounded continuation, eligible parents and child indicators, separate workspaces, and nested-create rollback | `ArticleServiceTests` on both providers |
| Scoped Article response and problem shapes, Location, legacy compatibility, reparent rejection, and authorization on continuation and writes | `ArticleEndpointTests` on both providers |
| Scoped ancestor paths, audited moves including moves to root, token conflicts, unavailable destinations, and rollback on audit failure | `ArticleEndpointTests.HierarchyRoutes_MoveAuditAndContextFollowTheAuthorizedWorkspace` on both providers |
| Ancestor limit and full-depth cycle check, archive eligibility, competing moves, concurrent content edits, and pre-commit cancellation | `ArticleServiceTests.Hierarchy_*` on both providers |
| Hierarchy upgrade preserves root and nested provenance, revision pointers, and subsequent search projection updates | `KnowledgeMigrationTests` on both providers |
| Archive and restore visibility across navigation, search, revision reads, and legacy HTTP. Includes owner-scoped recovery, checked versions, audit, and rollback | `ArticleEndpointTests.ArchiveRoutes_HideTheBranchAndRecoverOnlyEffectivelyActiveArticles` on both providers |
| Both commit orders for archive versus edits or child creation, competing moves, and cancellation | `ArticleServiceTests.Archive_*` on both providers |
| Relation HTTP creation, removal, directions, pagination with distinct current neighbor titles, archive visibility, validation, and workspace authorization | `ArticleEndpointTests.RelationRoutes_*` and scoped authorization tests on both providers |
| Typed cycle traversal, archive and restore, repeat removal, concurrent creates and archive, rollback, and database constraints | `ArticleServiceTests.Relations_*` on both providers |
| SQLite relation-page ancestry seeks by workspace and parent ID on a freshly migrated database before `ANALYZE` | `ArticleServiceTests.Relations_SqlitePageSeeksEachAncestorByIdBeforeAnalyze` |
| Overlapping HTTP requests hold a nested save in one workspace while a second client selects, lists, and reads another workspace | `ArticleEndpointTests.ScopedRoutes_InterleaveNestedCreationAndAnotherWorkspaceRead` on both providers |
| Discovery of all eight MCP tools over loopback Kestrel, schema checks, and HTTP parity for Article edits, search excerpts and revision IDs, ancestor paths, relation directions and conflicts, and paginated revision history | `ArticleMcpTests.DiscoversAllToolsAndSharesTheArticleWorkflowWithHttp` on both providers |
| MCP archive filtering, owned workspace selection, foreign IDs, scope arguments, membership changes, opt-in and loopback checks | `ArticleMcpTests` on the local host, with workspace authorization and Article visibility cases on both providers |
| An MCP client discovers and calls all eight tools on a nested requirement found by its Markdown. Chromium confirms the agent's exact edit, relation, and revision history. Stale writes from either client preserve the other client's save, and the HTTP export includes the shared work. | `tests/Knowledge.E2E.Tests/article-mcp.spec.js` against SQLite |

The [Milestone 3 completion record](archive/milestone-3-human-agent-surfaces-plan.md) maps this
coverage and the provider suites to the parent acceptance criteria.

Relational constraints reinforce write integrity; they do not replace workspace-filtered reads or
implement PostgreSQL row-level security. Legacy Article HTTP tests inject a trusted second workspace
at the host boundary; legacy requests cannot choose a workspace. This is not hosted authentication
coverage. The MCP provider tests inject PostgreSQL for application queries in the local test host.
A separate startup test verifies that the local MCP endpoint requires SQLite.

## Milestone 2 contract and exit evidence

[Issue #21](https://github.com/am-space/knowledge-management/issues/21) specifies the
[new contracts](knowledge-contracts.md#milestone-2-workspaces-and-navigation-contract) and
[browser behavior](frontend.md#workspace-selection-and-article-navigation).
The [archived Milestone 2 plan](archive/milestone-2-navigation-workspaces-plan.md#exit-criteria-and-review-evidence)
maps the parent criteria to tests and delivery PRs. The contract walkthrough below records the
expected results for individual scenarios.

| #21 criterion / scenario | Required result |
| --- | --- |
| AC-001: Create, list, rename, select owned workspace | Trimmed 1–200-unit name; duplicate names allowed; atomic workspace/owner membership creation; unchanged identity on rename; scoped request selects only an owned workspace |
| AC-001/002: Missing vs another owner's workspace | Same `404 workspace-not-found`, no identifying data; list includes only owned workspaces; denied trusted actor gives `403` |
| AC-002: A/B requests interleave under one owner | Each operation uses its own authorized workspace context; no global selection or cross-workspace reads/writes |
| AC-002: Viewer/editor membership without ownership | Personal-workspace list excludes it; workspace selection/rename and every scoped Article operation return the same `404` as an absent workspace: root/child list, create, get, and update; no Article data is disclosed or changed |
| AC-003: Existing client after workspace create/rename/select | Legacy routes and Location/response/error shapes unchanged; still target the original default; original IDs and revisions survive upgrade |
| AC-003: Nested node read/update via legacy default route | Content can be read/updated by ID; parent is unchanged, including when an unknown parent field is sent |
| AC-004: Root vs child query | Omitted parent lists roots; supplied parent lists only direct children; valid empty parent gives `200` empty page, absent/foreign/inactive/non-Article parent gives identical `404` |
| AC-004: More than 100 items, equal timestamps, rename/title edit | Each page is bounded; canonical ID breaks time ties identically on both providers; following cursors reaches all items exactly once without mutation; edits do not change order |
| AC-004: Invalid/mismatched cursor or concurrent insertion | Invalid token/scope/page size gives field-specific `400` after authorization; reauthorize every page; live-read insertion behavior matches contract and refresh reveals earlier inserts |
| AC-004: Cross-workspace node/cursor/child indicator | No foreign summary, title, revision version, or `hasChildren` information is returned; request authorization and explicit query scope cannot be replaced by token state |
| AC-005: Root/child create and invalid parent | Null/omitted parent creates root; eligible parent commits with node/revision 1/pointer; invalid syntax is `400`, absent/foreign/ineligible parent is `404`; failure leaves no partial writes |
| AC-005: Self-parent and attempted reparent | Domain rejects self-parent; both-provider constraints reject self/cross-workspace edges; scoped update rejects parent input without a content write; legacy updates cannot mutate it |
| AC-005: Provenance and upgrades | Initial parent is attributed by immutable node creator/time; later revisions retain it; old roots keep null parents and original revision history |
| AC-006: Fresh browser or cleared/unavailable storage | Authorized default loads; all existing roots/children and workspace pages are reachable without stored IDs; nested Articles can be reopened after reload |
| AC-006: Stale preference or destination load failure | Explicit unavailable workspace never silently falls back; show retry or explicit selection action; failed navigation preserves prior selection/draft |
| AC-006: Dirty draft, failed/conflicting save, A → B → A | Cancel preserves exact draft and scope; saves cannot retarget; obsolete callbacks cannot update the active editor/tree, even after returning to A |
| AC-007: Durable decision and references | ADR-0005 extends new-route selection while ADR-0004 remains unchanged; contracts, local-mode, frontend, schema guidance, and index agree on implemented vs pending behavior |

HTTP tests assert success fields, null/omitted distinctions, canonical IDs, scoped Location
values, Problem Details types and extensions, and error privacy. Both-provider tests cover
persisted ownership, foreign-workspace rejection, rollback, cursor ties, parent constraints, and
upgrade data preservation. Hosted PostgreSQL requests remain denied without a trusted context.
Chromium exercises the integrated navigation and draft flow through real HTTP and SQLite.

## Article structure and relation acceptance matrix

The rows below are acceptance scenarios for
[ADR-0008](adr/0008-article-structure-and-relation-audit.md) and its
[application contracts](knowledge-contracts.md#article-structure-and-relation-contracts).
Run each provider scenario with the same assertions on SQLite and PostgreSQL. Vary only the
provider setup and mechanisms used to arrange the fixture or interleave requests. Check live
state and persisted provenance after reloading from a fresh context. For races, use separate
connections and coordinate the interleaving. When both orders are specified, force each order.
The [executable evidence](#executable-evidence) lists the delivered scenarios. The remaining
coverage lands with the corresponding operations.

| Delivery | Scenario | Required result on both providers |
| --- | --- | --- |
| [#39](https://github.com/am-space/knowledge-management/issues/39), [#40](https://github.com/am-space/knowledge-management/issues/40) | Upgrade existing root and nested Articles with multiple revisions | Original parents, owner, creation attribution, node and revision IDs, and current pointers survive. Each Article starts at structure version 1. No synthetic change records. |
| #39 | Move a branch to another parent, then to the root | Context shows the new paths. Only the moved node's parent and structure version change. Each move records both parent values, including null for root, and the trusted actor and UTC time. Descendants keep direct parent links. |
| #39 | Move to self, to a descendant, or to a missing, foreign, or non-Article parent | Self gives validation failure. Descendant gives a hierarchy conflict. Absent and foreign destinations give the same scoped not-found result, including when the subject token is stale. No writes. |
| #39 / #40 | Two writers start with structure version 1 on the same Article. One moves it and the other archives it. | First commit changes the structure token to 2. Second returns the current token in a structure conflict. Exactly one audit record and the original current revision remain. |
| #39 | Two roots start at version 1. One request moves A below B and the other moves B below A. | Either move can win. The second rejects the cycle even though its own structure version is current. Exactly one parent and one audit record change. |
| #39 / [#38](https://github.com/am-space/knowledge-management/issues/38) | Move an active branch concurrently with an edit or content restore inside it | Both can succeed in either order. The move changes only the moved node's structure version. The content operation appends one revision with an exact pointer. Paths and content reflect both committed changes. |
| #40 | Archive C, then A in A → B → C. Restore A, then restore C. | While A is archived, root/child lists, child indicators, direct and revision reads, context, and search hide the branch. Recovery still locates B and C. Restoring A reveals A and B. C remains explicitly archived until its own restore. Existing revision IDs and search matches are reachable when visible again. |
| #40 | Edit or restore content by ID, create a child, or move into or out of a hidden branch | Ordinary content writes and nested create produce the scoped unavailable result. The move returns an archived-state conflict. An attempt to restore a descendant while an ancestor remains archived also conflicts. Legacy HTTP and MCP content access cannot bypass visibility. |
| #40 | Archive A while a client edits or creates below A | A content write that commits first is retained and then hidden. If A is archived first, the write sees the new ancestry and is rejected with no new node or revision. |
| #39 / #40 | Repeat an unchanged parent or status request with a current token, then retry a previously successful change with its old token | An eligible current-token request succeeds without increment or audit record. The stale repeat conflicts even if the requested state is now present. |
| [#41](https://github.com/am-space/knowledge-management/issues/41) | Create each relation type, list from both endpoints, and try a reversed equivalent, a self-link, and an unknown type | Symmetric links list once per endpoint. Reversing a symmetric pair is a duplicate. Directed lists distinguish incoming and outgoing, and reversing a directed edge forms a cycle. Same-pair edges can use different types. Self-links and unknown types fail validation. |
| #41 | Add a third link to close a triangle, using each type in turn. Include a triangle containing mixed types. | Symmetric and mixed-type cycles are accepted. A cycle using only `depends_on` or only `supersedes` is rejected. Rejections leave existing edges intact. |
| #41 | Link A → B → C with `depends_on`, archive B, then attempt C → A | Ordinary lists omit B's links. The attempted link still conflicts because the retained edges form a cycle with it. Restore B and both original links reappear with their original IDs. Creating or first removing an edge with a hidden endpoint conflicts. |
| #41 | Submit simultaneous equivalent creates or simultaneous opposite directed links | Exactly one new relation and its creation provenance commit. The losing request reports the applicable duplicate or cycle conflict. |
| #40 / #41 | Archive an ancestor while a client links an Article below it to an active Article outside the branch | An edge committed first stays stored and is hidden when archive commits. If archive commits first, the link sees the hidden endpoint, conflicts, and creates no edge or provenance. |
| #41 | Remove a live edge twice, recreate the edge, then retry removal by the first ID | Both removals by the old ID after the first success leave its original removal actor and time intact. The recreated edge has a new ID and remains live. Removing an absent or foreign ID is indistinguishable. Endpoint versions never change. |
| #39 / #40 / #41 | Address missing and foreign Articles, workspaces, and relation endpoints | Apply the same scoped absence response in each pair. A hidden Article ID from a foreign workspace cannot disclose its status, current version, content, or relations. Queries and mutation records stay in the trusted workspace. |
| #39 / #40 / #41 | Inject a failure during audit persistence and cancel after staging changes, before commit | Live parent and status, relation row and removal metadata, and all versions, audit records, and current pointers retain their earlier state. A subsequent valid request can commit once. |

## Test boundaries

.NET test projects live under `tests/`. Frontend component tests live beside their React source.
Browser tests and their independent Playwright dependencies live in `tests/Knowledge.E2E.Tests/`.
Architecture tests remain a reserved directory. The local MCP contract is verified on SQLite.
Shared Article service and HTTP coverage runs against SQLite and PostgreSQL. Hosted authentication,
vector search, background work, and AI processing are deferred.

Run focused checks while iterating and full verification before delivery. Never report unavailable,
skipped, or sandbox-blocked checks as passed. A local pass does not establish CI success; the
completing pull request must pass CI before closing the milestone.
