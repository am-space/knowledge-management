# Knowledge.Web

The React, TypeScript, Vite, and Material UI client provides a workspace picker, a server-backed
Article tree, and a Markdown editor and preview. It saves revisioned changes through the typed
HTTP client. During development, Vite proxies
`/health` and `/api` to `http://localhost:5080`. `KNOWLEDGE_API_PROXY_TARGET` overrides the
development proxy for isolated browser verification.

```bash
npm run dev --prefix src/Knowledge.Web
```

Production assets are created with `npm run build --prefix src/Knowledge.Web`. Deployment hosting
is intentionally deferred until a reproducible application image is introduced.

Create, rename, and switch personal workspaces through the workspace picker. Browse roots and
expand direct children in the selected workspace. The browser may remember the active workspace ID,
and the tree loads Article lists from the server on every visit. See the [frontend reference](../../docs/frontend.md).

The initial editor uses a labelled multiline text field so source round-trips without conversion,
and `react-markdown` renders the preview without enabling raw HTML. CodeMirror remains a candidate
for a later, more capable editor, and React Flow remains a candidate for an optional graph view.
