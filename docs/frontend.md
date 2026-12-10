# Web frontend

The web client uses React, TypeScript, and Vite. Material UI is the base component system, with a
custom neutral and compact theme rather than an unmodified default Material appearance.

## Planned application shell

```text
┌──────────────────────────────────────────────────────────────┐
│ Workspace │ Search │ Create knowledge │ Account              │
├────────────────┬───────────────────────────┬─────────────────┤
│ Knowledge tree │ Markdown editor / preview │ Context panel   │
│ Favorites      │                           │ Relations       │
│ Recent         │                           │ Dependencies    │
│ Archived       │                           │ Consistency     │
├────────────────┴───────────────────────────┴─────────────────┤
│ Save state │ Revision │ Background status                   │
└──────────────────────────────────────────────────────────────┘
```

## Component direction

Material UI provides the application shell, forms, dialogs, drawers, menus, tabs, lists, alerts,
tooltips, progress indicators, and theming. MUI X Community Tree View is the initial hierarchy
candidate. Do not depend on Pro-only reordering, lazy loading, or virtualization without a separate
licensing and product decision.

Specialized components should be selected when the corresponding feature is implemented:

- an exact Markdown editor if the source textarea no longer meets editing needs;
- an optional interactive graph view after graph navigation proves useful.

CodeMirror and React Flow are current candidates, not accepted dependencies.

## Workspace selection and Article navigation

The web client uses the [Milestone 2 HTTP contract](knowledge-contracts.md#milestone-2-workspaces-and-navigation-contract)
to list, create, and rename personal workspaces. The **Active workspace** picker switches between
owned workspaces. When loaded names repeat, their IDs distinguish the options. Creating a workspace
adds it to the picker so the user can choose when to switch. Renaming updates the label and preserves
the current Article or draft.

Use **Download workspace export** to save the selected workspace as a versioned JSON file. The
action shows progress while the server assembles and sends the file. Switching workspaces cancels
a pending export, and the download leaves the Article and its draft in place.
[Workspace portability](workspace-portability.md#download-a-workspace)

On startup the workspace list supplies the authorized default ID. The browser may remember the
last workspace ID and validates it through its workspace route before listing roots. If the
remembered workspace is unavailable or its ID is malformed, the user must choose a workspace or
explicitly open the default. Network and server failures offer retry. An unavailable storage API
allows the default to open as usual. The client stores only the active workspace preference. After
reload, open Articles by expanding their ancestor branches. The Milestone 1 browser index is
ignored, and saved roots and descendants are discoverable from empty storage.

### Tree and paging

Choose an Article to load its current revision. Expand an Article to request its direct children,
and use **New** or an Article's **New child** button to create a root or a child. The workspace
picker, roots, and each expanded branch offer **Load more** when the server returns a continuation.
Failed continuations retain earlier results and can be retried. A rejected cursor offers a refresh
from the first page. The client merges pages by ID and keeps the server's creation-time and ID order.

A successful create opens the saved Article and refreshes the tree along its path, following
continuations until the Article is visible. If that read fails, the editor still shows the saved
revision and the affected branch offers a retry. Article updates change displayed titles and
revision indicators in place.

### Search articles

Open **Search articles** in the tree to find saved titles and Markdown anywhere in the active
workspace, including collapsed branches. Type words into **Title or Markdown** and press **Enter**
or select **Search**. Each result shows the matched revision and its excerpt as literal text.
Change the query and submit again to start a new search. **Load more results** continues the same
search and moves focus to the first newly loaded result. Failed pages can be retried, and a rejected
continuation offers **Refresh results**.

Use **Tab** to move between controls or **Down Arrow** from the query to the first result. The arrow
keys move between results, and **Enter** opens the selected Article's current revision in the editor.
If the Article was edited after the search, the editor opens the newer revision. A result becomes
the tree selection when its branch is visible. **Escape** closes the dialog and restores focus to
**Search articles**. Opening a result uses the same unsaved-draft confirmation as the tree. Declining
it leaves the dialog and draft available. Choose the result again to retry a failed open. Editing or
resubmitting the query clears that alert. Closing the dialog cancels a pending open. Switching
workspaces starts search with an empty query.

See the [workspace Article search contract](knowledge-contracts.md#workspace-article-search) for
query matching and pagination rules.

### Drafts and navigation

The source editor keeps Markdown as a multiline string in a textarea that scrolls for long documents
and previews it with `react-markdown`.
Preview links open in a separate tab and raw HTML rendering is disabled. Read and save results supply
the editor's concurrency version. A conflict preserves the draft and offers **Reload server version**.

Switching workspaces or Articles, reloading the current Article, and starting a new root or child
draft all ask for confirmation when there are unsaved changes. Cancel preserves the draft, its
workspace and parent, and the previous revision. An approved switch commits after the destination
loads successfully. Editing is disabled while a destination is opening, and the newest navigation
request supersedes older ones. A failed destination or save leaves the draft available. A browser
reload or tab close uses the browser's unsaved-changes prompt where supported.

Tree expansion and paging leave the editor intact. The UI locks editor navigation during Article
writes. Scoped clients send the selected workspace on every Article request. Workspace transitions
reset the tree and fence pending reads, and stale summaries cannot overwrite a newer revision label.

### Revision history

In a saved Article, open **Revision history** to see revisions newest first. **Revision to inspect**
shows the selected version's title, creation time, author identifier, and exact Markdown as plain
text. **Compare with** picks a second version. The dialog reports whether the titles and Markdown
match and displays both versions side by side on wide screens or stacked on narrow screens. Use
**Load more revisions** to reach older versions. A failed page has a retry, and an invalid cursor
offers **Refresh revisions** from the first page. Use **Tab** to move through the dialog, the native
select controls to choose versions, and **Escape** to return focus to **Revision history**.

To restore the version in **Revision to inspect**, choose **Restore revision** and confirm the source
and the expected current version. A successful restore appends a new revision, updates the tree and
editor revision indicator, and announces the new version. Any unsaved title and Markdown stay in
the editor and can be saved against the newly restored version. Restore uses the latest version
observed by the history dialog. If another writer has advanced it, the dialog reports the newer
version and offers **Refresh history**. Refreshing leaves the editor draft in place. Select the
source and confirm again against the refreshed version to retry.

See the [Article revision history contract](knowledge-contracts.md#article-revision-history).

### Article context and relations

Open **Article context** from a saved Article to see its ancestor path, the editor's revision, and
the Article's status. Select an ancestor or a related Article to open it. This uses the same
unsaved-draft confirmation as the tree. Declining the confirmation or a failed open leaves the
context and draft available. For paths longer than the server's 100-ancestor limit, open the first
listed ancestor to continue toward the root.

**Related articles** groups visible relations by the other Article. **Relates to** is symmetric.
**Depends on** and **Supersedes** point from the open Article when created. The reverse directions
appear as **Required by** and **Superseded by**. To add a relation, choose its type and search for a
saved Article in the active workspace, then select **Create relation**. Each **Remove** action
confirms and removes that specific relation. Older loaded links remain visible when a continuation
fails and can be retried. Duplicate links, directed cycles, and unavailable or archived endpoints
have distinct feedback. **Refresh relations** reads the latest visible edges and titles in the same
page request. Opening a related Article loads its full content.

### Move, archive, and recovery

In **Article context**, open **Move article** and search for a new parent, or move to the workspace
root. The server validates the destination and checks the structure version observed by the
context view. If another writer changed it, use **Refresh context**, then choose the operation
again. On success, the context and tree refresh. Moving preserves the Article identity, its
descendants, its content revision, and any unsaved title or Markdown.

**Archive article** asks for confirmation, then hides the Article and its descendants from ordinary
navigation and search. An open draft stays visible and read-only with saving and revision history
unavailable until the branch is restored. An explicitly archived Article can be restored in its
context if its ancestors are active.

Open **Article recovery** from the workspace tree or an archived context and browse from the roots
into a branch. Recovery lists both active and archived Articles with their revision and effective
status, so active ancestors and descendants hidden by archive are discoverable. Restore a blocking
ancestor before restoring any explicitly archived descendant. An inherited archive clears when
its ancestors are restored, and an explicitly archived descendant still needs its own restore.
Recovery writes use the observed structure version and offer **Refresh recovery** for a stale view.
Continuations can be loaded and retried. On restore, the refreshed tree uses the original Article
and revision IDs. An open draft can resume editing with its original content-concurrency token.

The context and recovery views open as dialogs, full screen on narrow layouts. Use **Tab** to move
through controls, **Enter** to activate them, and **Escape** to close and return focus to the
launcher. The destination pickers use the same keyboard search as the workspace tree.

See the [Article structure and relation contracts](knowledge-contracts.md#article-structure-and-relation-contracts).

## Browser verification

`scripts/verify.sh --e2e` runs Chromium against Vite, ASP.NET Core, and a temporary SQLite database.
It covers exact Markdown, immutable revision saves, a real concurrent writer, draft preservation,
and workspace creation, renaming, and switching. A second workflow seeds a root through the
original HTTP route, creates a child beyond the first page, and verifies the tree and workspace
preference on reload. It opens saved content from an independent browser context and again after
clearing storage. Component tests exercise failed and superseded requests, pagination, draft safety,
and unavailable storage.

The search browser workflow opens a nested Markdown match with the keyboard across narrow dark and
desktop light layouts. It verifies workspace scope, draft confirmation, focus restoration, and tree
selection.

The revision history workflow exercises a document with 1,200 sections through the source editor,
preview, save, exact comparison, restore, and reopen. It verifies keyboard access, history retry,
and draft preservation across a real concurrent write in SQLite. Component tests cover pagination,
metadata, exact whitespace, canceled confirmation, and restore failures.

The context browser workflow verifies typed relations, keyboard destination selection, a concurrent
move, and ancestor-first archive recovery while preserving a draft. It runs in narrow dark and
desktop light layouts against SQLite. Component tests cover failed context loads, invalid move
destinations, stale structure versions, relation conflicts, and draft-safe navigation and recovery.

## Client boundaries

- Business invariants and workspace authorization remain on the server.
- Frontend validation provides feedback but is not the only enforcement.
- API types must match HTTP contracts, including optionality and error semantics.
- Touched flows must handle loading, empty, error, authorization, keyboard, accessibility, and
  narrow-screen states.
- Do not add a global state-management library until application state demonstrates a concrete need.

See [ADR-0003](adr/0003-react-and-material-ui-web-client.md).
