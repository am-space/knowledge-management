import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import App from './App'
import type { Article, ArticleRelation, ArticleSearchHit, ArticleSummary } from './articleClient'
import type { Workspace } from './workspaceClient'

const createdAt = '2026-08-31T17:00:00Z'
const createdBy = '50c68ff7-a599-4bf8-849b-775c84919f9a'
const personal: Workspace = { id: '616fa41a-20c4-4677-9af0-77f6d2e685ca', name: 'Personal', createdAt, createdBy }
const research: Workspace = { id: '7f6387ae-08d9-4adf-956d-726e55291c00', name: 'Research', createdAt, createdBy }
const missingId = '6316ceeb-140f-4f66-9e90-7136da2989bf'
const preferenceKey = 'knowledge.activeWorkspaceId'

function fixture(lastDigit: number, title: string, parent: Article | null = null, workspace = personal): Article {
  const id = `8a73e7fc-58e8-463b-9f3d-d2d641380ad${lastDigit}`
  return {
    id, workspaceId: workspace.id, parentId: parent?.id ?? null, type: 'article', status: 'active', structureVersion: 1, createdAt, createdBy,
    currentRevision: { id, version: 1, title, contentMarkdown: `# ${title}\n`, createdAt, createdBy },
  }
}

const root = fixture(1, 'First article')
const sibling = fixture(2, 'Second article')
const child = fixture(3, 'Nested article', root)
const nextChild = fixture(7, 'Later child', root)
const distant = fixture(4, 'Last child', child)
const otherRoot = fixture(5, 'Research article', null, research)

function summary(article: Article, hasChildren = false): ArticleSummary {
  const { id, workspaceId, parentId, type, createdAt, currentRevision } = article
  return { id, workspaceId, parentId, type, createdAt, title: currentRevision.title,
    currentRevisionId: currentRevision.id, currentRevisionVersion: currentRevision.version, hasChildren }
}

const articlePath = (workspace: Workspace, article?: Article) =>
  `/api/workspaces/${workspace.id}/articles${article ? `/${article.id}` : ''}`

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function list(items: ArticleSummary[], nextCursor: string | null = null) {
  return json({ items, nextCursor })
}

function searchHit(article: Article, excerpt = article.currentRevision.contentMarkdown): ArticleSearchHit {
  return {
    id: article.id, workspaceId: article.workspaceId, title: article.currentRevision.title, excerpt,
    revisionId: article.currentRevision.id, revisionVersion: article.currentRevision.version,
  }
}

function workspaces(items = [research, personal], nextCursor: string | null = null) {
  return json({ items, nextCursor, defaultWorkspaceId: personal.id })
}

function workspaceProblem(status: 403 | 404) {
  return json({ type: `urn:knowledge:problem:workspace-${status === 403 ? 'access-denied' : 'not-found'}` }, status)
}

function mockServer(
  handler?: (url: URL, init?: RequestInit) => Response | Promise<Response> | undefined,
) {
  return vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const url = new URL(String(input), 'http://localhost')
    const custom = handler?.(url, init)
    if (custom !== undefined) return custom
    if (url.pathname === '/health/ready') return json({ status: 'Healthy', checks: [] })
    if (url.pathname === '/api/workspaces') return workspaces()
    for (const workspace of [personal, research]) {
      if (url.pathname === `/api/workspaces/${workspace.id}`) return json(workspace)
    }
    const parentId = url.searchParams.get('parentId')
    if (url.pathname === articlePath(personal) && !init?.method) {
      if (parentId === root.id) return list([summary(child)])
      if (parentId === child.id) return list([])
      if (parentId === null) return list([summary(root, true), summary(sibling)])
    }
    if (url.pathname === articlePath(research) && !init?.method) return list([summary(otherRoot)])
    for (const article of [root, sibling, child, otherRoot]) {
      const workspace = article.workspaceId === personal.id ? personal : research
      if (url.pathname === articlePath(workspace, article) && !init?.method) return json(article)
    }
    throw new Error(`Unexpected request ${init?.method ?? 'GET'} ${url.pathname}${url.search}`)
  })
}

function deferredResponse() {
  let resolve!: (response: Response) => void
  const promise = new Promise<Response>((resolvePromise) => { resolve = resolvePromise })
  return { promise, resolve }
}

function exportResponse(workspace: Workspace, body: BodyInit, status = 200) {
  return new Response(body, {
    status,
    headers: {
      'Content-Type': 'application/json; charset=utf-8',
      'Content-Disposition': `attachment; filename="workspace-${workspace.id}.json"`,
    },
  })
}

function mockDownloads() {
  const url = 'blob:http://localhost/workspace-export'
  const create = vi.fn<(blob: Blob) => string>().mockReturnValue(url)
  const revoke = vi.fn()
  vi.stubGlobal('URL', class extends URL {
    static createObjectURL = create
    static revokeObjectURL = revoke
  })
  const downloads: { url: string; filename: string }[] = []
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
    downloads.push({ url: this.href, filename: this.download })
  })
  return { url, downloads, create, revoke }
}

const button = (name: string) => screen.getByRole('button', { name })
const activeWorkspace = () => screen.getByRole('combobox', { name: 'Active workspace' })
const switchTo = (workspace: Workspace) => fireEvent.change(activeWorkspace(), { target: { value: workspace.id } })
const title = () => screen.getByRole('textbox', { name: /^Title/ })
const source = () => screen.getByRole('textbox', { name: 'Markdown source' })
const row = (name: string, version = 1) => screen.findByRole('button', { name: `${name} Revision ${version}` })
const edit = (value: string) => {
  const input = source()
  act(() => input.focus())
  fireEvent.input(input, { target: { value } })
}
const click = (name: string) => fireEvent.click(button(name))
const searchDialog = () => within(screen.getByRole('dialog', { name: 'Search articles' }))
const historyDialog = () => within(screen.getByRole('dialog', { name: 'Revision history' }))
const contextDialog = () => within(screen.getByRole('dialog', { name: 'Article context' }))
const recoveryDialog = () => within(screen.getByRole('dialog', { name: 'Article recovery' }))

function structure({ id, workspaceId, parentId, status, structureVersion }: Article) {
  return { id, workspaceId, parentId, status, structureVersion }
}

function context(article: Article, ancestors: Article[] = []) {
  return json({ article: structure(article), hasMoreAncestors: false,
    ancestors: ancestors.map(({ id, parentId, currentRevision }) => ({ id, parentId, title: currentRevision.title })) })
}

function problem(type: string, status: number, extra?: object) {
  return json({ type: `urn:knowledge:problem:${type}`, ...extra }, status)
}

async function pickTarget(label: string, article: Article) {
  fireEvent.click(contextDialog().getByRole('button', { name: label }))
  const picker = within(screen.getByRole('dialog', { name: label }))
  fireEvent.change(picker.getByRole('textbox', { name: 'Title or Markdown' }), { target: { value: article.currentRevision.title } })
  fireEvent.click(picker.getByRole('button', { name: 'Search' }))
  fireEvent.click(await picker.findByRole('button', { name: `${article.currentRevision.title}, revision 1` }))
}

function submitSearch(query: string) {
  fireEvent.change(searchDialog().getByRole('textbox', { name: 'Title or Markdown' }), { target: { value: query } })
  fireEvent.click(searchDialog().getByRole('button', { name: 'Search' }))
}

async function openFirst() {
  fireEvent.click(await row('First article'))
  await waitFor(() => {
    expect(source()).toBeEnabled()
    expect(source()).toHaveValue(root.currentRevision.contentMarkdown)
  })
}

beforeEach(() => localStorage.clear())
afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals() })

test('discovers roots and children in the server default with unavailable browser storage', async () => {
  localStorage.setItem('knowledge.localArticleIds', JSON.stringify([missingId]))
  const readStorage = vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => { throw new DOMException('Denied', 'SecurityError') })
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new DOMException('Denied', 'SecurityError') })
  const fetchMock = mockServer()
  render(<App />)
  await row('First article')
  expect(activeWorkspace()).toHaveValue(personal.id)
  expect(screen.queryByText('Research article')).not.toBeInTheDocument()
  click('Expand First article')
  fireEvent.click(await row('Nested article'))
  await waitFor(() => expect(source()).toHaveValue(child.currentRevision.contentMarkdown))
  expect(activeWorkspace()).toHaveValue(personal.id)
  expect(readStorage.mock.calls).toEqual([[preferenceKey]])
  expect(fetchMock.mock.calls.every(([url]) => !String(url).startsWith('/api/articles'))).toBe(true)
})

test.each(['invalid', 'missing', 'forbidden', 'offline'])('handles a %s remembered selection without silently loading the default', async (failure) => {
  localStorage.setItem(preferenceKey, failure === 'invalid' ? 'bad-workspace-id' : missingId)
  let online = false
  const fetchMock = mockServer((url) => {
    if (url.pathname === `/api/workspaces/${missingId}`) {
      if (failure === 'missing') return workspaceProblem(404)
      if (failure === 'forbidden') return workspaceProblem(403)
      if (!online) throw new TypeError('offline')
      return json({ ...research, id: missingId })
    }
    if (url.pathname === `/api/workspaces/${missingId}/articles`) return list([])
  })
  render(<App />)
  const messages = { invalid: /remembered workspace ID is invalid/, missing: /Workspace not found/,
    forbidden: /Workspace access denied/, offline: /server could not be reached/ }
  expect(await screen.findByRole('alert')).toHaveTextContent(messages[failure as keyof typeof messages])
  expect(screen.queryByRole('button', { name: 'Download workspace export' })).not.toBeInTheDocument()
  expect(fetchMock.mock.calls.some(([url]) => url === articlePath(personal))).toBe(false)
  if (failure === 'offline') {
    online = true
    click('Retry navigation')
    await screen.findByText('No articles yet.')
    expect(activeWorkspace()).toHaveValue(missingId)
  } else {
    click('Open default workspace')
    await row('First article')
    expect(activeWorkspace()).toHaveValue(personal.id)
  }
})

test('loads workspace continuations, distinguishes duplicate names, and creates and renames an owned workspace', async () => {
  const created = { ...research, name: 'Analysis', id: missingId }
  const last = { ...research, name: personal.name }
  const delayedDirectory = deferredResponse()
  const fetchMock = mockServer((url, init) => {
    if (url.pathname === `/api/workspaces/${personal.id}` && init?.method === 'PUT') return json({ ...personal, name: 'Renamed' })
    if (url.pathname === `/api/workspaces/${created.id}`) return json(created)
    if (url.pathname === articlePath(created)) return list([])
    if (url.pathname === '/api/workspaces') {
      if (init?.method === 'POST') return json(created, 201)
      if (url.searchParams.get('cursor') === 'more-workspaces') return delayedDirectory.promise
      if (url.searchParams.get('cursor') === 'last-workspaces') return workspaces([last])
      return workspaces([personal], 'more-workspaces')
    }
  })
  render(<App />)
  await row('First article')
  click('Load more workspaces')
  click('Rename workspace')
  const name = screen.getByRole('textbox', { name: /^Workspace name/ })
  expect(name).toHaveFocus()
  fireEvent.change(name, { target: { value: 'Renamed' } })
  click('Save name')
  await screen.findByText('Workspace renamed.')
  await act(async () => delayedDirectory.resolve(workspaces([personal, { ...research, name: 'Renamed' }], 'last-workspaces')))
  expect(screen.getByRole('option', { name: `Renamed (${personal.id})` })).toBeInTheDocument()
  expect(screen.getByRole('option', { name: `Renamed (${research.id})` })).toBeInTheDocument()
  expect(activeWorkspace()).toHaveValue(personal.id)
  click('Load more workspaces')
  await screen.findByRole('option', { name: 'Personal' })
  click('New workspace')
  fireEvent.change(screen.getByRole('textbox', { name: /^Workspace name/ }), { target: { value: 'Analysis' } })
  click('Create workspace')
  await screen.findByRole('option', { name: 'Analysis' })
  expect(activeWorkspace()).toHaveValue(personal.id)
  switchTo(created)
  await screen.findByText('No articles yet.')
  expect(activeWorkspace()).toHaveValue(created.id)
  const writes = fetchMock.mock.calls.filter(([, init]) => init?.method)
  expect(writes.map(([url, init]) => [url, init?.method, JSON.parse(String(init?.body))])).toEqual([
    [`/api/workspaces/${personal.id}`, 'PUT', { name: 'Renamed' }],
    ['/api/workspaces', 'POST', { name: 'Analysis' }],
  ])
})

test('downloads the selected workspace attachment once and releases its object URL', async () => {
  const { url, downloads, create, revoke } = mockDownloads()
  const deferred = deferredResponse()
  const path = `/api/workspaces/${research.id}/export`
  const fetchMock = mockServer((request) => {
    if (request.pathname === path) return deferred.promise
  })
  render(<App />)
  await row('First article')
  switchTo(research)
  await row('Research article')
  click('Download workspace export')
  const pending = button('Preparing workspace export…')
  expect(pending).toBeDisabled()
  fireEvent.click(pending)
  expect(fetchMock.mock.calls.filter(([request]) => String(request).endsWith('/export')).map(([request]) => request)).toEqual([path])
  expect(downloads).toEqual([])

  const exportJson = '{"formatVersion":1,"workspace":{"name":"Research 雪"}}\n'
  await act(async () => deferred.resolve(exportResponse(research, exportJson)))
  expect(downloads).toEqual([{ url, filename: `workspace-${research.id}.json` }])
  expect(await create.mock.calls[0][0].text()).toBe(exportJson)
  expect(button('Download workspace export')).toBeEnabled()
  await waitFor(() => expect(revoke).toHaveBeenCalledExactlyOnceWith(url))
})

test.each([
  {
    status: 404,
    type: 'workspace-not-found',
    title: 'Workspace not found.',
    detail: 'The selected workspace is unavailable.',
  },
  {
    status: 409,
    type: 'workspace-export-incomplete',
    title: 'The workspace export is incomplete.',
    detail: 'An Article is missing its current revision.',
    articleId: root.id,
  },
])('shows the export Problem Details for $status without downloading', async ({ status, type, title, detail, articleId }) => {
  const { create } = mockDownloads()
  mockServer((url) => {
    if (url.pathname === `/api/workspaces/${personal.id}/export`) {
      return problem(type, status, { title, detail, articleId })
    }
  })
  render(<App />)
  await row('First article')
  click('Download workspace export')
  const alert = await screen.findByRole('alert')
  expect(alert).toHaveTextContent(title)
  expect(alert).toHaveTextContent(detail)
  if (articleId) expect(alert).toHaveTextContent(`Affected Article ${articleId}`)
  expect(create).not.toHaveBeenCalled()
  expect(button('Download workspace export')).toBeEnabled()
})

test('does not save a partial response or an interrupted attachment body', async () => {
  const { create } = mockDownloads()
  const interruptedBody = new ReadableStream({
    start(controller) {
      controller.enqueue(new TextEncoder().encode('{"formatVersion":'))
      controller.error(new TypeError('Connection closed'))
    },
  })
  const responses = [
    exportResponse(personal, '{"formatVersion":', 206),
    exportResponse(personal, interruptedBody),
  ]
  mockServer((url) => {
    if (url.pathname === `/api/workspaces/${personal.id}/export`) return responses.shift()
  })
  render(<App />)
  await row('First article')
  click('Download workspace export')
  expect(await screen.findByRole('alert')).toHaveTextContent('The server did not return a workspace export file.')
  click('Download workspace export')
  expect(await screen.findByRole('alert')).toHaveTextContent('The server could not be reached.')
  expect(create).not.toHaveBeenCalled()
})

test('rejects malformed JSON in a successful export and downloads the unchanged file on retry', async () => {
  const { create, downloads, revoke, url } = mockDownloads()
  const exportJson = '{\r\n  "formatVersion": 1,\r\n  "workspace": {"name": "Personal 雪"}\r\n}\r\n'
  const responses = [
    exportResponse(personal, '{"formatVersion":1,"workspace":'),
    exportResponse(personal, exportJson),
  ]
  mockServer((request) => {
    if (request.pathname === `/api/workspaces/${personal.id}/export`) return responses.shift()
  })
  render(<App />)
  await row('First article')
  click('Download workspace export')
  expect(await screen.findByRole('alert')).toHaveTextContent('The server returned an unreadable response.')
  expect(downloads).toEqual([])
  expect(create).not.toHaveBeenCalled()

  expect(button('Download workspace export')).toBeEnabled()
  click('Download workspace export')
  await waitFor(() => expect(downloads).toEqual([{ url, filename: `workspace-${personal.id}.json` }]))
  expect(await create.mock.calls[0][0].text()).toBe(exportJson)
  expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  await waitFor(() => expect(revoke).toHaveBeenCalledExactlyOnceWith(url))
})

test('cancels the download when the selected workspace changes', async () => {
  const { create } = mockDownloads()
  const deferred = deferredResponse()
  let signal: AbortSignal | undefined
  mockServer((url, init) => {
    if (url.pathname === `/api/workspaces/${personal.id}/export`) {
      signal = init?.signal ?? undefined
      return deferred.promise
    }
  })
  render(<App />)
  await row('First article')
  click('Download workspace export')
  switchTo(research)
  await row('Research article')
  expect(signal?.aborted).toBe(true)
  await act(async () => deferred.resolve(exportResponse(personal, '{"formatVersion":1}')))
  expect(create).not.toHaveBeenCalled()
  expect(button('Download workspace export')).toBeEnabled()
})

test('keeps pages on child continuation failure, retries the cursor and restarts a rejected cursor', async () => {
  const cursorReads: (string | null)[] = []
  mockServer((url) => {
    if (url.searchParams.get('parentId') !== root.id) return
    const cursor = url.searchParams.get('cursor')
    cursorReads.push(cursor)
    if (cursor === null) return list([summary(child)], 'child+page/2=')
    if (cursorReads.length === 2) return json({ title: 'Unable to list articles.' }, 500)
    if (cursorReads.length === 3) return json({ errors: { cursor: ['Cursor was rejected.'] } }, 400)
    return list([summary(child), summary(nextChild)])
  })
  render(<App />)
  await openFirst()
  edit('draft survives paging')
  expect(source()).toHaveValue('draft survives paging')
  expect(button('Save')).toBeEnabled()
  click('Expand First article')
  await row('Nested article')
  click('Load more child articles')
  expect(await screen.findByRole('alert')).toHaveTextContent('Unable to list articles')
  expect(button('Nested article Revision 1')).toBeInTheDocument()
  click('Retry articles')
  expect(await screen.findByRole('alert')).toHaveTextContent('Cursor was rejected.')
  click('Refresh articles')
  await screen.findByRole('button', { name: 'Load more child articles' })
  click('Load more child articles')
  await row('Later child')
  expect(screen.getAllByRole('button', { name: 'Nested article Revision 1' })).toHaveLength(1)
  expect(cursorReads).toEqual([null, 'child+page/2=', 'child+page/2=', null, 'child+page/2='])
  expect(source()).toHaveValue('draft survives paging')
})

test('saves a nested draft under its original parent and reveals it through later pages even after collapsing an ancestor', async () => {
  let created = false
  const fetchMock = mockServer((url, init) => {
    if (init?.method === 'POST') {
      created = true
      return json(distant, 201)
    }
    if (url.searchParams.get('parentId') === child.id) {
      return created && url.searchParams.has('cursor') ? list([summary(distant)]) : list([], created ? 'new-child' : null)
    }
  })
  const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
  render(<App />)
  await row('First article')
  click('Expand First article')
  await row('Nested article')
  click('New child under Nested article')
  expect(title()).toHaveFocus()
  fireEvent.change(title(), { target: { value: distant.currentRevision.title } })
  edit(distant.currentRevision.contentMarkdown)
  click('Collapse First article')
  switchTo(research)
  expect(confirm).toHaveBeenCalledOnce()
  expect(activeWorkspace()).toHaveValue(personal.id)
  expect(screen.getByText('Child of Nested article')).toBeInTheDocument()
  click('Create')
  const savedRow = await row('Last child')
  expect(savedRow).toHaveAttribute('aria-current', 'true')
  expect(fetchMock.mock.calls.filter(([, init]) => init?.method === 'POST').map(([url, init]) => [
    url, JSON.parse(String(init?.body)),
  ])).toEqual([[articlePath(personal), { title: 'Last child', contentMarkdown: '# Last child\n', parentId: child.id }]])
})

test('keeps a successful root create open if refreshing its page fails and retries the read only', async () => {
  const created = fixture(6, 'Saved article')
  let didCreate = false
  let didFail = false
  const fetchMock = mockServer((url, init) => {
    if (url.pathname !== articlePath(personal)) return
    if (init?.method === 'POST') {
      didCreate = true
      return json(created, 201)
    }
    if (!didCreate) return
    if (!didFail) {
      didFail = true
      return json({ title: 'Unable to refresh.' }, 500)
    }
    return list([summary(root), summary(created)])
  })
  render(<App />)
  await row('First article')
  click('Create article')
  expect(title()).toHaveFocus()
  fireEvent.change(title(), { target: { value: created.currentRevision.title } })
  edit(created.currentRevision.contentMarkdown)
  click('Create')
  expect(await screen.findByRole('alert')).toHaveTextContent('Unable to refresh.')
  expect(screen.getByText('Saved revision 1')).toBeInTheDocument()
  expect(source()).toHaveValue(created.currentRevision.contentMarkdown)
  click('Retry articles')
  expect(await row('Saved article')).toHaveAttribute('aria-current', 'true')
  expect(fetchMock.mock.calls.filter(([, init]) => init?.method === 'POST')).toHaveLength(1)
})

test('keeps the active draft when discard is declined or an approved destination fails to load', async () => {
  const nextRoots = deferredResponse()
  mockServer((url) => {
    if (url.pathname === articlePath(research)) return nextRoots.promise
  })
  const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValue(true)
  render(<App />)
  await openFirst()
  edit('  Exact draft  \n')
  click('Second article Revision 1')
  expect(source()).toHaveValue('  Exact draft  \n')
  switchTo(research)
  expect(source()).toBeDisabled()
  expect(activeWorkspace()).toHaveValue(personal.id)
  await act(async () => nextRoots.resolve(workspaceProblem(403)))
  expect(await screen.findByRole('alert')).toHaveTextContent('Workspace access denied.')
  expect(source()).toBeEnabled()
  expect(source()).toHaveValue('  Exact draft  \n')
  expect(button('First article Revision 1')).toHaveAttribute('aria-current', 'true')
  expect(confirm).toHaveBeenCalledTimes(2)
})

test('cannot adopt an obsolete Article or child page after switching A → B → A', async () => {
  const oldArticle = deferredResponse()
  const oldChildren = deferredResponse()
  const obsoleteSignals: AbortSignal[] = []
  mockServer((url, init) => {
    if (url.pathname === articlePath(personal, root)) {
      obsoleteSignals.push(init!.signal!)
      return oldArticle.promise
    }
    if (url.searchParams.get('parentId') === root.id) {
      if (obsoleteSignals.length < 2) {
        obsoleteSignals.push(init!.signal!)
        return oldChildren.promise
      }
      return list([summary(child)])
    }
  })
  render(<App />)
  await row('First article')
  click('Expand First article')
  expect(screen.getByText('Loading child articles…')).toBeInTheDocument()
  click('First article Revision 1')
  switchTo(research)
  await row('Research article')
  switchTo(personal)
  await row('First article')
  click('Expand First article')
  await row('Nested article')
  fireEvent.click(await row('Second article'))
  await waitFor(() => expect(source()).toHaveValue(sibling.currentRevision.contentMarkdown))
  await act(async () => {
    oldArticle.resolve(json(root))
    oldChildren.resolve(json({ title: 'Old branch error' }, 500))
  })
  expect(source()).toHaveValue(sibling.currentRevision.contentMarkdown)
  expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  expect(obsoleteSignals.map((signal) => signal.aborted)).toEqual([true, true])
})

test('the last Article or workspace navigation wins even if a newer request finishes first', async () => {
  const old = deferredResponse()
  const workspace = deferredResponse()
  mockServer((url) => {
    if (url.pathname === articlePath(personal, root)) return old.promise
    if (url.pathname === `/api/workspaces/${research.id}`) return workspace.promise
  })
  render(<App />)
  await row('First article')
  click('First article Revision 1')
  click('Second article Revision 1')
  await waitFor(() => expect(source()).toHaveValue(sibling.currentRevision.contentMarkdown))
  await act(async () => old.resolve(json({ title: 'Old error' }, 500)))
  expect(source()).toHaveValue(sibling.currentRevision.contentMarkdown)

  switchTo(research)
  click('New')
  expect(title()).toHaveFocus()
  fireEvent.change(title(), { target: { value: 'New local draft' } })
  await act(async () => workspace.resolve(json(research)))
  expect(activeWorkspace()).toHaveValue(personal.id)
  expect(title()).toHaveValue('New local draft')
  expect(screen.queryByRole('alert')).not.toBeInTheDocument()
})

test('shows literal search excerpts, retains a failed page, and can restart a rejected continuation', async () => {
  const first = deferredResponse()
  const continuations = [json({ title: 'Search unavailable' }, 503), json({ errors: { cursor: ['Invalid cursor.'] } }, 400)]
  const requests: (string | null)[] = []
  const query = 'release + notes'
  const excerpt = 'Read **release notes** <b>here</b>.'
  mockServer((url) => {
    if (url.pathname !== `${articlePath(personal)}/search`) return
    if (url.searchParams.get('q') !== query) return json({ items: [], nextCursor: null })
    const cursor = url.searchParams.get('cursor')
    requests.push(cursor)
    if (cursor) return continuations.shift()
    return requests.length === 1 ? first.promise : json({ items: [searchHit(child)], nextCursor: 'fresh' })
  })
  render(<App />)
  await row('First article')
  button('Search articles').focus()
  click('Search articles')
  expect(searchDialog().getByRole('textbox', { name: 'Title or Markdown' })).toHaveFocus()
  submitSearch(query)
  expect(searchDialog().getByRole('status')).toHaveTextContent('Searching…')
  await act(async () => first.resolve(json({ items: [searchHit(root, excerpt)], nextCursor: 'continuation+1' })))
  const result = await searchDialog().findByRole('button', { name: 'First article, revision 1' })
  expect(result).toHaveAccessibleDescription(excerpt)
  expect(within(result).getByText(excerpt)).toBeInTheDocument()
  fireEvent.click(searchDialog().getByRole('button', { name: 'Load more results' }))
  expect(await searchDialog().findByRole('alert')).toHaveTextContent('Search unavailable')
  expect(result).toBeInTheDocument()
  fireEvent.click(searchDialog().getByRole('button', { name: 'Retry search' }))
  expect(await searchDialog().findByRole('alert')).toHaveTextContent('Invalid cursor.')
  expect(result).toBeInTheDocument()
  fireEvent.click(searchDialog().getByRole('button', { name: 'Refresh results' }))
  expect(await searchDialog().findByRole('button', { name: 'Nested article, revision 1' })).toBeVisible()
  expect(result).not.toBeInTheDocument()
  expect(requests).toEqual([null, 'continuation+1', 'continuation+1', null])
  submitSearch('missing')
  expect(await searchDialog().findByText('No articles match this search.')).toBeVisible()
})

test('appends paged search results and lets the keyboard open the current revision', async () => {
  const updated = { ...sibling, currentRevision: { ...sibling.currentRevision, version: 2, contentMarkdown: 'Newer Markdown.' } }
  mockServer((url) => {
    if (url.pathname === articlePath(personal, sibling)) return json(updated)
    if (url.pathname === `${articlePath(personal)}/search`) {
      return url.searchParams.has('cursor') ? json({ items: [searchHit(sibling)], nextCursor: null })
        : json({ items: [searchHit(root)], nextCursor: 'more' })
    }
  })
  render(<App />)
  await row('First article')
  click('Search articles')
  submitSearch('article')
  fireEvent.click(await searchDialog().findByRole('button', { name: 'Load more results' }))
  const second = await searchDialog().findByRole('button', { name: 'Second article, revision 1' })
  await waitFor(() => expect(second).toHaveFocus())
  const query = searchDialog().getByRole('textbox', { name: 'Title or Markdown' })
  query.focus()
  fireEvent.keyDown(query, { key: 'ArrowDown' })
  const first = searchDialog().getByRole('button', { name: 'First article, revision 1' })
  expect(first).toHaveFocus()
  fireEvent.keyDown(first, { key: 'ArrowDown' })
  expect(second).toHaveFocus()
  fireEvent.click(second)
  await waitFor(() => expect(source()).toHaveValue('Newer Markdown.'))
  expect(await row('Second article', 2)).toHaveAttribute('aria-current', 'true')
  expect(title()).toHaveFocus()
})

test('ignores late responses after the query changes and after switching workspaces', async () => {
  const obsoleteQuery = deferredResponse()
  const obsoleteWorkspace = deferredResponse()
  const obsoleteSignals: AbortSignal[] = []
  mockServer((url, init) => {
    if (!url.pathname.endsWith('/articles/search')) return
    if (url.searchParams.get('q') === 'old') {
      obsoleteSignals.push(init!.signal!)
      return obsoleteQuery.promise
    }
    if (url.searchParams.get('q') === 'pending') {
      obsoleteSignals.push(init!.signal!)
      return obsoleteWorkspace.promise
    }
    const active = url.pathname === `${articlePath(research)}/search` ? otherRoot : root
    return json({ items: [searchHit(active)], nextCursor: null })
  })
  render(<App />)
  await row('First article')
  click('Search articles')
  submitSearch('old')
  submitSearch('new')
  await searchDialog().findByRole('button', { name: 'First article, revision 1' })
  await act(async () => obsoleteQuery.resolve(json({ items: [searchHit(sibling)], nextCursor: null })))
  expect(searchDialog().queryByText('Second article')).not.toBeInTheDocument()
  submitSearch('pending')
  fireEvent.keyDown(searchDialog().getByRole('textbox', { name: 'Title or Markdown' }), { key: 'Escape' })
  expect(button('Search articles')).toHaveFocus()
  switchTo(research)
  await row('Research article')
  click('Search articles')
  expect(searchDialog().getByRole('textbox')).toHaveValue('')
  submitSearch('new')
  await searchDialog().findByRole('button', { name: 'Research article, revision 1' })
  await act(async () => obsoleteWorkspace.resolve(json({ title: 'Obsolete error' }, 500)))
  expect(searchDialog().queryByRole('alert')).not.toBeInTheDocument()
  expect(obsoleteSignals.map((signal) => signal.aborted)).toEqual([true, true])
})

test('declining, failing, or canceling a search result open preserves the draft and selection', async () => {
  const canceledOpen = deferredResponse()
  const openSignals: AbortSignal[] = []
  mockServer((url, init) => {
    if (url.pathname === `${articlePath(personal)}/search`) return json({ items: [searchHit(sibling)], nextCursor: null })
    if (url.pathname === articlePath(personal, sibling)) {
      openSignals.push(init!.signal!)
      return openSignals.length === 1 ? json({ title: 'Read failed' }, 503) : canceledOpen.promise
    }
  })
  const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValue(true)
  render(<App />)
  await openFirst()
  edit('Exact unsaved draft  \n')
  click('Search articles')
  submitSearch('article')
  const hit = await searchDialog().findByRole('button', { name: 'Second article, revision 1' })
  fireEvent.click(hit)
  expect(openSignals).toHaveLength(0)
  fireEvent.click(hit)
  expect(await searchDialog().findByRole('alert')).toHaveTextContent('Read failed')
  fireEvent.click(hit)
  expect(hit).toHaveAttribute('aria-disabled', 'true')
  fireEvent.click(searchDialog().getByRole('button', { name: 'Close' }))
  await act(async () => canceledOpen.resolve(json(sibling)))
  expect(openSignals[1].aborted).toBe(true)
  expect(confirm).toHaveBeenCalledTimes(3)
  expect(source()).toBeEnabled()
  expect(source()).toHaveValue('Exact unsaved draft  \n')
  expect(button('First article Revision 1')).toHaveAttribute('aria-current', 'true')
})

test('clears a failed result open when the search is resubmitted or the query changes', async () => {
  mockServer((url) => {
    if (url.pathname === `${articlePath(personal)}/search`) {
      const items = url.searchParams.get('q') === 'article' ? [searchHit(sibling)] : []
      return json({ items, nextCursor: null })
    }
    if (url.pathname === articlePath(personal, sibling)) return json({}, 404)
  })
  render(<App />)
  await row('First article')
  click('Search articles')
  submitSearch('article')
  fireEvent.click(await searchDialog().findByRole('button', { name: 'Second article, revision 1' }))
  expect(await searchDialog().findByRole('alert')).toHaveTextContent('Article not found.')

  fireEvent.click(searchDialog().getByRole('button', { name: 'Search' }))
  expect(searchDialog().queryByRole('alert')).not.toBeInTheDocument()
  fireEvent.click(await searchDialog().findByRole('button', { name: 'Second article, revision 1' }))
  expect(await searchDialog().findByRole('alert')).toHaveTextContent('Article not found.')

  fireEvent.change(searchDialog().getByRole('textbox', { name: 'Title or Markdown' }), { target: { value: 'absent' } })
  expect(searchDialog().queryByRole('alert')).not.toBeInTheDocument()
  fireEvent.click(searchDialog().getByRole('button', { name: 'Search' }))
  expect(await searchDialog().findByText('No articles match this search.')).toBeVisible()
  expect(searchDialog().queryByRole('alert')).not.toBeInTheDocument()
})

test('preserves exact Markdown and revision on failed and conflicting saves, and protects conflict reload', async () => {
  const old = { ...root, currentRevision: { ...root.currentRevision, version: 3 } }
  const updated = { ...root, currentRevision: { ...root.currentRevision, contentMarkdown: '# Server \n', version: 4 } }
  const pending = deferredResponse()
  let latest = old
  const fetchMock = mockServer((url, init) => {
    if (url.pathname === articlePath(personal, root)) return init?.method === 'PUT' ? pending.promise : json(latest)
  })
  const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValue(true)
  render(<App />)
  await openFirst()
  const markdown = '\n# Draft\n\n- one  \n- two\n'
  edit(markdown)
  fireEvent.click(screen.getByRole('tab', { name: 'Preview' }))
  expect(screen.getByRole('heading', { name: 'Draft' })).toBeInTheDocument()
  fireEvent.click(screen.getByRole('tab', { name: 'Markdown source' }))
  expect(source()).toHaveValue(markdown)
  click('Save')
  expect(activeWorkspace()).toBeDisabled()
  expect(title()).toBeDisabled()
  expect(button('New')).toBeDisabled()
  latest = updated
  await act(async () => pending.resolve(json({ currentRevisionVersion: 4 }, 409)))
  expect(await screen.findByRole('alert')).toHaveTextContent('now revision 4')
  expect(source()).toHaveValue(markdown)
  click('Reload server version')
  expect(source()).toHaveValue(markdown)
  click('Reload server version')
  await waitFor(() => expect(source()).toHaveValue('# Server \n'))
  expect(confirm).toHaveBeenCalledTimes(2)
  const write = fetchMock.mock.calls.find(([, init]) => init?.method === 'PUT')
  expect(JSON.parse(String(write?.[1]?.body))).toEqual({
    expectedRevisionVersion: 3, title: 'First article', contentMarkdown: markdown,
  })
})

test('loads, retries, and compares scoped revision pages without changing the editor', async () => {
  const first = deferredResponse()
  const continuation = deferredResponse()
  const revisionsPath = `${articlePath(personal, root)}/revisions`
  const earlier = { ...sibling.currentRevision, title: 'Earlier title', contentMarkdown: '\r\n# Original  \r\n\t<raw> 雪\r\n' }
  const latest = { ...root.currentRevision, version: 2 }
  let firstRequests = 0
  let moreRequests = 0
  let continuedSignal: AbortSignal | undefined
  const fetchMock = mockServer((url, init) => {
    if (url.pathname !== revisionsPath) return
    expect(url.searchParams.get('pageSize')).toBe('10')
    if (url.searchParams.get('cursor') === 'older + page') {
      if (moreRequests++ === 0) return json({ title: 'Could not load older revisions.' }, 500)
      if (moreRequests === 2) return json({ items: [earlier], nextCursor: 'another' })
    }
    if (url.searchParams.get('cursor') === 'another') {
      continuedSignal = init?.signal ?? undefined
      return continuation.promise
    }
    if (firstRequests++ === 0) return first.promise
    return json({ items: [latest], nextCursor: 'older + page' })
  })
  render(<App />)
  await openFirst()
  edit('My unsaved draft')
  const launcher = button('Revision history')
  fireEvent.click(launcher)
  expect(historyDialog().getByRole('button', { name: 'Close' })).toHaveFocus()
  expect(historyDialog().getByRole('status')).toHaveTextContent('Loading revision history')
  await act(async () => first.resolve(json({ title: 'History temporarily unavailable.' }, 503)))
  expect(await historyDialog().findByRole('alert')).toHaveTextContent('History temporarily unavailable.')
  fireEvent.click(historyDialog().getByRole('button', { name: 'Retry history' }))
  const selector = await historyDialog().findByRole('combobox', { name: 'Revision to inspect' })
  expect(selector).toHaveValue(latest.id)
  expect(historyDialog().getByRole('combobox', { name: 'Compare with' })).toBeDisabled()
  fireEvent.click(historyDialog().getByRole('button', { name: 'Load more revisions' }))
  expect(await historyDialog().findByRole('alert')).toHaveTextContent('Could not load older revisions.')
  expect(selector).toHaveValue(latest.id)
  fireEvent.click(historyDialog().getByRole('button', { name: 'Retry history' }))
  const compareWith = historyDialog().getByRole('combobox', { name: 'Compare with' })
  await within(compareWith).findByRole('option', { name: 'Revision 1' })
  fireEvent.change(compareWith, { target: { value: earlier.id } })
  expect(historyDialog().getByText('Titles differ. Markdown differs.')).toBeVisible()
  const earlierDetails = within(historyDialog().getByRole('region', { name: 'Revision 1' }))
  expect(earlierDetails.getByText('Earlier title')).toBeVisible()
  expect(earlierDetails.getByText(`Author ${createdBy}`)).toBeVisible()
  expect(earlierDetails.getByText(new Date(createdAt).toLocaleString())).toHaveAttribute('datetime', createdAt)
  expect(earlierDetails.getByRole('region', { name: 'Markdown for revision 1' }).textContent).toBe(earlier.contentMarkdown)
  expect(historyDialog().getByRole('region', { name: 'Markdown for revision 2' }).textContent).toBe(latest.contentMarkdown)

  fireEvent.click(historyDialog().getByRole('button', { name: 'Load more revisions' }))
  expect(historyDialog().getAllByRole('status')[0]).toHaveTextContent('Loading more revisions')
  fireEvent.keyDown(historyDialog().getByRole('button', { name: 'Close' }), { key: 'Escape' })
  await waitFor(() => expect(launcher).toHaveFocus())
  expect(continuedSignal?.aborted).toBe(true)
  await act(async () => continuation.resolve(json({ items: [], nextCursor: null })))
  expect(source()).toHaveValue('My unsaved draft')
  expect(fetchMock.mock.calls.every(([, init]) => !init?.method)).toBe(true)
})

test('confirms restore, handles stale state, and keeps the unsaved draft after a successful restore', async () => {
  const original = root.currentRevision
  const second = { ...sibling.currentRevision, version: 2 }
  const third = { ...child.currentRevision, version: 3 }
  const restored = { ...root, currentRevision: { ...original, id: distant.currentRevision.id, version: 4 } }
  const inFlight = deferredResponse()
  const revisionsPath = `${articlePath(personal, root)}/revisions`
  const expectedVersions: number[] = []
  let latest = [second, original]
  mockServer((url, init) => {
    if (url.pathname === articlePath(personal, root)) return json({ ...root, currentRevision: second })
    if (url.pathname === revisionsPath) return json({ items: latest, nextCursor: null })
    if (url.pathname === `${revisionsPath}/${original.id}/restore` && init?.method === 'POST') {
      expectedVersions.push(JSON.parse(String(init.body)).expectedRevisionVersion)
      if (expectedVersions.length === 1) return inFlight.promise
      if (expectedVersions.length === 2) return json({ title: 'Restore unavailable.' }, 503)
      return json(restored)
    }
  })
  const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValue(true)
  render(<App />)
  fireEvent.click(await row('First article'))
  await waitFor(() => {
    expect(title()).toHaveValue(second.title)
    expect(title()).toHaveFocus()
  })
  fireEvent.input(title(), { target: { value: 'Draft title' } })
  edit('Draft Markdown  \n')
  click('Revision history')
  const inspectOriginal = async () => fireEvent.change(await historyDialog().findByRole('combobox', { name: 'Revision to inspect' }), {
    target: { value: original.id },
  })
  const restore = () => historyDialog().getByRole('button', { name: 'Restore revision 1' })
  await inspectOriginal()
  fireEvent.click(restore())
  expect(expectedVersions).toEqual([])
  fireEvent.click(restore())
  expect(historyDialog().getByRole('status')).toHaveTextContent('Restoring revision')
  const close = historyDialog().getByRole('button', { name: 'Close' })
  expect(close).toBeDisabled()
  fireEvent.keyDown(close, { key: 'Escape' })
  expect(restore()).toBeDisabled()
  latest = [third, second, original]
  await act(async () => inFlight.resolve(json({ currentRevisionVersion: 3 }, 409)))
  expect(await historyDialog().findByRole('alert')).toHaveTextContent('The server is now at revision 3. Your draft is preserved.')
  expect(restore()).toBeDisabled()
  fireEvent.click(historyDialog().getByRole('button', { name: 'Refresh history' }))
  await historyDialog().findByRole('option', { name: 'Revision 3' })
  expect(expectedVersions).toEqual([2])
  await inspectOriginal()
  fireEvent.click(restore())
  expect(await historyDialog().findByRole('alert')).toHaveTextContent('Restore unavailable.')
  fireEvent.click(restore())
  expect(await screen.findByText('Restored revision 1 as revision 4. Your unsaved draft is preserved.')).toBeVisible()
  expect(expectedVersions).toEqual([2, 3, 3])
  expect(confirm).toHaveBeenLastCalledWith('Restore revision 1 as a new revision after revision 3? Your unsaved draft will stay in the editor.')
  expect(await row('First article', 4)).toHaveAttribute('aria-current', 'true')
  expect(button('Revision history')).toHaveFocus()
  expect(title()).toHaveValue('Draft title')
  expect(source()).toHaveValue('Draft Markdown  \n')
  expect(button('Save')).toBeEnabled()
})

test('refreshes stale article context before moving and preserves the content draft and revision', async () => {
  const first = deferredResponse()
  const childPath = articlePath(personal, child)
  const changes: object[] = []
  let latest = child
  let views = 0
  mockServer((url, init) => {
    if (url.pathname === `${childPath}/context`) {
      if (views++ === 0) return first.promise
      return context(latest, latest.parentId ? [root] : [])
    }
    if (url.pathname === `${childPath}/relations`) return json({ items: [], nextCursor: null, relatedArticles: [] })
    if (url.pathname === `${articlePath(personal)}/search`) {
      return json({ items: [searchHit(child), searchHit(distant)], nextCursor: null })
    }
    if (url.pathname === `${childPath}/parent` && init?.method === 'PUT') {
      changes.push(JSON.parse(String(init.body)))
      if (changes.length === 1) return problem('article-not-found', 404)
      if (changes.length === 2) return problem('hierarchy-conflict', 409)
      if (changes.length === 3) {
        latest = { ...latest, structureVersion: 4 }
        return problem('structure-conflict', 409, { currentStructureVersion: 4 })
      }
      latest = { ...latest, parentId: null, structureVersion: 5 }
      return json(structure(latest))
    }
    if (url.pathname === articlePath(personal) && latest.parentId === null) {
      const parent = url.searchParams.get('parentId')
      return list(parent ? [] : [summary(root), summary(sibling), summary(latest)])
    }
  })
  render(<App />)
  await row('First article')
  click('Expand First article')
  fireEvent.click(await row('Nested article'))
  await waitFor(() => expect(title()).toHaveFocus())
  fireEvent.input(title(), { target: { value: 'Draft title' } })
  edit('Draft body  \n')
  const launcher = button('Article context')
  fireEvent.click(launcher)
  expect(contextDialog().getByText('Loading article context…')).toBeVisible()
  await act(async () => first.resolve(json({ title: 'Context unavailable.' }, 503)))
  expect(await contextDialog().findByRole('alert')).toHaveTextContent('Context unavailable.')
  fireEvent.click(contextDialog().getByRole('button', { name: 'Refresh context' }))
  const path = await contextDialog().findByRole('navigation', { name: 'Article path' })
  expect(within(path).getByRole('button', { name: 'First article' })).toBeVisible()
  expect(within(path).getByText('Nested article')).toHaveAttribute('aria-current', 'page')
  expect(contextDialog().getByText('Revision 1')).toBeVisible()
  fireEvent.click(contextDialog().getByRole('button', { name: 'Move article' }))
  await pickTarget('Choose new parent', distant)
  const move = contextDialog().getByRole('button', { name: 'Move to selected parent' })
  fireEvent.click(move)
  expect(await contextDialog().findByRole('alert')).toHaveTextContent('The article or destination is unavailable')
  fireEvent.click(move)
  expect(await contextDialog().findByRole('alert')).toHaveTextContent('cannot be moved under one of its descendants')
  fireEvent.click(move)
  expect(await contextDialog().findByRole('alert')).toHaveTextContent('now at structure version 4')
  expect(move).toBeDisabled()
  fireEvent.click(contextDialog().getByRole('button', { name: 'Refresh context' }))
  fireEvent.click(await contextDialog().findByRole('button', { name: 'Move article' }))
  fireEvent.click(contextDialog().getByRole('button', { name: 'Move to workspace root' }))
  await contextDialog().findByText('Article moved to the workspace root.')
  const movedPath = await contextDialog().findByRole('navigation', { name: 'Article path' })
  expect(within(movedPath).queryByRole('button', { name: 'First article' })).not.toBeInTheDocument()
  expect(changes).toEqual([
    { parentId: distant.id, expectedStructureVersion: 1 }, { parentId: distant.id, expectedStructureVersion: 1 },
    { parentId: distant.id, expectedStructureVersion: 1 }, { parentId: null, expectedStructureVersion: 4 },
  ])
  fireEvent.keyDown(contextDialog().getByRole('button', { name: 'Close' }), { key: 'Escape' })
  expect(await row('Nested article')).toHaveAttribute('aria-current', 'true')
  expect(launcher).toHaveFocus()
  expect(title()).toHaveValue('Draft title')
  expect(source()).toHaveValue('Draft body  \n')
})

test('shows relation directions, handles relation conflicts, and navigates to a related article through the draft guard', async () => {
  const path = articlePath(personal, root)
  const outgoing: ArticleRelation = { id: 'existing', workspaceId: personal.id, sourceId: root.id, targetId: sibling.id,
    type: 'depends_on', direction: 'outgoing', createdAt, createdBy }
  const incoming: ArticleRelation = { ...outgoing, id: 'incoming', sourceId: child.id, targetId: root.id, direction: 'incoming' }
  const created: ArticleRelation = { ...outgoing, id: 'created', type: 'supersedes' }
  let relations = [outgoing, incoming]
  let createCount = 0
  let removed = ''
  let openFailure = false
  mockServer((url, init) => {
    if (url.pathname === `${path}/context`) return context(root)
    if (url.pathname === `${path}/relations`) {
      if (init?.method === 'POST') {
        expect(JSON.parse(String(init.body))).toEqual({ type: 'supersedes', targetId: sibling.id })
        createCount++
        if (createCount === 1) return problem('relation-conflict', 409, { reason: 'duplicate' })
        if (createCount === 2) return problem('relation-conflict', 409, { reason: 'cycle' })
        relations = [...relations, created]
        return json(created, 201)
      }
      const continuation = url.searchParams.has('cursor')
      return json({
        items: continuation ? relations.slice(1) : relations.slice(0, 1),
        nextCursor: continuation ? null : 'next',
        relatedArticles: (continuation ? [child, sibling] : [sibling]).map(({ id, currentRevision }) => ({ id, title: currentRevision.title })),
      })
    }
    if (url.pathname === `${articlePath(personal)}/search`) return json({ items: [searchHit(sibling)], nextCursor: null })
    if (url.pathname === `/api/workspaces/${personal.id}/relations/${created.id}` && init?.method === 'DELETE') {
      removed = created.id
      relations = relations.filter((relation) => relation.id !== removed)
      return new Response(null, { status: 204 })
    }
    if (openFailure && url.pathname === articlePath(personal, sibling)) return problem('article-not-found', 404)
  })
  const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true)
  render(<App />)
  await openFirst()
  edit('Keep this draft')
  click('Article context')
  expect(await contextDialog().findByText('Depends on', { selector: 'p' })).toBeVisible()
  fireEvent.click(contextDialog().getByRole('button', { name: 'Load more relations' }))
  expect(await contextDialog().findByText('Required by')).toBeVisible()
  fireEvent.change(contextDialog().getByRole('combobox', { name: 'Relation type' }), { target: { value: 'supersedes' } })
  await pickTarget('Choose related article', sibling)
  const create = contextDialog().getByRole('button', { name: 'Create relation' })
  fireEvent.click(create)
  expect(await contextDialog().findByRole('alert')).toHaveTextContent('This relation already exists.')
  fireEvent.click(create)
  expect(await contextDialog().findByRole('alert')).toHaveTextContent('This relation would create a cycle.')
  fireEvent.click(create)
  await contextDialog().findByText('Relation created.')
  fireEvent.click(await contextDialog().findByRole('button', { name: 'Load more relations' }))
  fireEvent.click(await contextDialog().findByRole('button', { name: 'Remove relation supersedes Second article' }))
  await contextDialog().findByText('Relation removed.')
  expect(removed).toBe(created.id)
  const related = await contextDialog().findByRole('button', { name: 'Second article' })
  confirm.mockReturnValueOnce(false)
  fireEvent.click(related)
  expect(contextDialog().queryByRole('alert')).not.toBeInTheDocument()
  openFailure = true
  fireEvent.click(related)
  expect(await contextDialog().findByRole('alert')).toHaveTextContent('Article not found or unavailable.')
  openFailure = false
  fireEvent.click(related)
  await waitFor(() => {
    expect(title()).toHaveValue('Second article')
    expect(title()).toHaveFocus()
  })
})

test('uses recovery metadata for an inherited archive and keeps a blocked draft through ancestor restoration', async () => {
  const archivedRoot: Article = { ...root, status: 'archived', structureVersion: 2 }
  const childPath = articlePath(personal, child)
  let archived = false
  const writes: object[] = []
  mockServer((url, init) => {
    if (url.pathname === `${childPath}/context`) return archived ? problem('article-not-found', 404) : context(child, [root])
    if (url.pathname === `${childPath}/recovery`) return json({ ...structure(child), effectiveStatus: archived ? 'archived' : 'active' })
    if (url.pathname === `${childPath}/relations`) return json({ items: [], nextCursor: null, relatedArticles: [] })
    if (url.pathname === `${articlePath(personal)}/recovery`) {
      const item = archived ? archivedRoot : root
      return json({ items: [{ ...summary(item, true), ...structure(item), effectiveStatus: item.status }], nextCursor: null })
    }
    if (url.pathname === `${articlePath(personal, root)}/status` && init?.method === 'PUT') {
      writes.push(JSON.parse(String(init.body)))
      archived = false
      return json({ ...structure(root), structureVersion: 3 })
    }
  })
  vi.spyOn(window, 'confirm').mockReturnValue(true)
  render(<App />)
  await row('First article')
  click('Expand First article')
  fireEvent.click(await row('Nested article'))
  await waitFor(() => expect(title()).toHaveFocus())
  edit('Draft under a blocked ancestor')
  archived = true
  click('Article context')
  expect(await contextDialog().findByText('Archived by ancestor')).toBeVisible()
  expect(contextDialog().queryByRole('button', { name: 'Restore article' })).not.toBeInTheDocument()
  fireEvent.click(contextDialog().getByRole('button', { name: 'Close' }))
  expect(source()).toHaveAttribute('readonly')
  expect(button('Save')).toBeDisabled()
  click('Article recovery')
  fireEvent.click(await recoveryDialog().findByRole('button', { name: 'Restore First article' }))
  await recoveryDialog().findByText('Restored “First article”.')
  fireEvent.click(recoveryDialog().getByRole('button', { name: 'Close' }))
  expect(source()).not.toHaveAttribute('readonly')
  expect(source()).toHaveValue('Draft under a blocked ancestor')
  expect(button('Save')).toBeEnabled()
  expect(writes).toEqual([{ status: 'active', expectedStructureVersion: 2 }])
})

test('ignores a recovery read superseded by a fresh article context', async () => {
  const pending = deferredResponse()
  const path = articlePath(personal, root)
  let visits = 0
  let recoverySignal: AbortSignal | undefined
  mockServer((url, init) => {
    if (url.pathname === `${path}/context`) return visits++ === 0 ? problem('article-not-found', 404) : context(root)
    if (url.pathname === `${path}/recovery`) {
      recoverySignal = init?.signal ?? undefined
      return pending.promise
    }
    if (url.pathname === `${path}/relations`) return json({ items: [], nextCursor: null, relatedArticles: [] })
  })
  render(<App />)
  await openFirst()
  edit('Draft stays editable')
  click('Article context')
  await waitFor(() => expect(recoverySignal).toBeDefined())
  fireEvent.click(contextDialog().getByRole('button', { name: 'Refresh context' }))
  expect(await contextDialog().findByText('Active')).toBeVisible()
  expect(recoverySignal?.aborted).toBe(true)
  await act(async () => pending.resolve(json({ ...structure(root), status: 'archived', effectiveStatus: 'archived' })))
  expect(contextDialog().queryByText('Archived')).not.toBeInTheDocument()
  fireEvent.click(contextDialog().getByRole('button', { name: 'Close' }))
  expect(source()).not.toHaveAttribute('readonly')
  expect(source()).toHaveValue('Draft stays editable')
})

test('a late root page cannot replace a newer saved title and version', async () => {
  const stale = deferredResponse()
  const updated = { ...root, currentRevision: { ...root.currentRevision, title: 'Edited title', version: 2 } }
  mockServer((url, init) => {
    if (url.pathname === articlePath(personal)) {
      return url.searchParams.has('cursor') ? stale.promise : list([summary(root, true)], 'next')
    }
    if (url.pathname === articlePath(personal, root) && init?.method === 'PUT') return json(updated)
  })
  render(<App />)
  await openFirst()
  click('Load more articles')
  fireEvent.change(title(), { target: { value: 'Edited title' } })
  click('Save')
  await row('Edited title', 2)
  await act(async () => stale.resolve(list([summary(root, true), summary(sibling)])))
  await row('Second article')
  expect(button('Edited title Revision 2')).toHaveAttribute('aria-current', 'true')
  expect(screen.queryByText('First article')).not.toBeInTheDocument()
})

test('shows field validation and not-found failures without dropping the new draft', async () => {
  let childAttempts = 0
  mockServer((url, init) => {
    if (url.pathname === articlePath(personal) && init?.method === 'POST') {
      return json({ errors: { title: ['Title is required.'] } }, 400)
    }
    if (url.pathname === articlePath(personal, child)) {
      childAttempts += 1
      return json({}, 404)
    }
  })
  vi.spyOn(window, 'confirm').mockReturnValue(true)
  render(<App />)
  await row('First article')
  click('New child under First article')
  fireEvent.change(title(), { target: { value: '   ' } })
  edit('My draft')
  click('Create')
  expect(await screen.findByRole('alert')).toHaveTextContent('Title is required.')
  expect(title()).toHaveAccessibleDescription('Title is required.')
  click('Expand First article')
  fireEvent.click(await row('Nested article'))
  await screen.findByText('Article not found.')
  expect(source()).toHaveValue('My draft')
  expect(childAttempts).toBe(1)
})

test('preserves exact empty Markdown and clears the unload warning after a successful save', async () => {
  const updated = { ...root, currentRevision: { ...root.currentRevision, contentMarkdown: '', version: 2 } }
  mockServer((url, init) => {
    if (url.pathname === articlePath(personal, root) && init?.method === 'PUT') return json(updated)
  })
  const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false)
  render(<App />)
  await openFirst()
  edit('')
  expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(false)
  fireEvent.click(screen.getByRole('tab', { name: 'Preview' }))
  expect(screen.getByText('Nothing to preview yet.')).toBeInTheDocument()
  click('Save')
  await row('First article', 2)
  expect(window.dispatchEvent(new Event('beforeunload', { cancelable: true }))).toBe(true)
  switchTo(research)
  await row('Research article')
  expect(confirm).not.toHaveBeenCalled()
})

test('opens preview links in a separate tab and retains the draft', async () => {
  mockServer()
  render(<App />)
  await row('First article')
  click('New')
  const markdown = '[External](https://example.com) and [Local](/another-page)'
  edit(markdown)
  fireEvent.click(screen.getByRole('tab', { name: 'Preview' }))
  for (const [name, href] of [['External', 'https://example.com'], ['Local', '/another-page']]) {
    const link = screen.getByRole('link', { name })
    expect(link).toHaveAttribute('href', href)
    expect(link).toHaveAttribute('target', '_blank')
    expect(link).toHaveAttribute('rel', 'noopener noreferrer')
  }
  fireEvent.click(screen.getByRole('tab', { name: 'Markdown source' }))
  expect(source()).toHaveValue(markdown)
})

test('retries an unreachable initial workspace page and aborts active reads on unmount', async () => {
  const saved = deferredResponse()
  let attempt = 0
  let signal: AbortSignal | undefined
  mockServer((url, init) => {
    if (url.pathname === '/api/workspaces' && attempt++ === 0) throw new TypeError('offline')
    if (url.pathname === articlePath(personal, root)) {
      signal = init?.signal ?? undefined
      return saved.promise
    }
  })
  const view = render(<App />)
  expect(await screen.findByRole('alert')).toHaveTextContent('The server could not be reached.')
  click('Retry workspaces')
  fireEvent.click(await row('First article'))
  await waitFor(() => expect(signal).toBeDefined())
  view.unmount()
  expect(signal?.aborted).toBe(true)
  await act(async () => saved.resolve(json(root)))
})

test('validates a remembered workspace and retains its latest name when a page lists an older name', async () => {
  localStorage.setItem(preferenceKey, research.id)
  const fetchMock = mockServer((url) => {
    if (url.pathname === '/api/workspaces') {
      return url.searchParams.has('cursor') ? workspaces([research]) : workspaces([personal], 'unloaded')
    }
    if (url.pathname === `/api/workspaces/${research.id}`) return json({ ...research, name: 'Updated research' })
  })
  render(<App />)
  await row('Research article')
  expect(activeWorkspace()).toHaveValue(research.id)
  expect(screen.getByRole('option', { name: 'Updated research' })).toBeVisible()
  expect(fetchMock.mock.calls.some(([url]) => url === '/api/workspaces?cursor=unloaded')).toBe(false)
  click('Load more workspaces')
  await waitFor(() => expect(screen.queryByText('Loading workspaces…')).not.toBeInTheDocument())
  expect(screen.getByRole('option', { name: 'Updated research' })).toBeVisible()
})

test('retains the active workspace and Article after a workspace continuation fails', async () => {
  let attempts = 0
  mockServer((url) => {
    if (url.pathname !== '/api/workspaces') return
    if (!url.searchParams.has('cursor')) return workspaces([personal], 'unloaded')
    if (attempts++ === 0) return json({ title: 'Unable to list workspaces.' }, 500)
    return workspaces([research])
  })
  render(<App />)
  await openFirst()
  click('Load more workspaces')
  expect(await screen.findByRole('alert')).toHaveTextContent('Unable to list workspaces.')
  expect(activeWorkspace()).toHaveValue(personal.id)
  expect(source()).toHaveValue(root.currentRevision.contentMarkdown)
  click('Retry workspaces')
  await screen.findByRole('option', { name: 'Research' })
  expect(source()).toHaveValue(root.currentRevision.contentMarkdown)
})

test('reports a timed out root list and retries workspace opening explicitly', async () => {
  const timeout = new AbortController()
  let attempts = 0
  vi.spyOn(AbortSignal, 'timeout').mockImplementation(() => timeout.signal)
  mockServer((url, init) => {
    if (url.pathname === articlePath(personal) && attempts++ === 0) {
      return new Promise<Response>((_, reject) => {
        init!.signal!.addEventListener('abort', () => reject(init!.signal!.reason), { once: true })
      })
    }
  })
  render(<App />)
  await screen.findByText('Opening workspace…')
  await waitFor(() => expect(attempts).toBe(1))
  await act(async () => timeout.abort())
  expect(await screen.findByRole('alert')).toHaveTextContent('The request timed out.')
  click('Retry navigation')
  await row('First article')
  expect(activeWorkspace()).toHaveValue(personal.id)
})
