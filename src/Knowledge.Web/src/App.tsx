import AddOutlined from '@mui/icons-material/AddOutlined'
import ArticleOutlined from '@mui/icons-material/ArticleOutlined'
import CloudDoneOutlined from '@mui/icons-material/CloudDoneOutlined'
import CloudOffOutlined from '@mui/icons-material/CloudOffOutlined'
import HistoryOutlined from '@mui/icons-material/HistoryOutlined'
import RefreshOutlined from '@mui/icons-material/RefreshOutlined'
import SaveOutlined from '@mui/icons-material/SaveOutlined'
import SearchOutlined from '@mui/icons-material/SearchOutlined'
import { Alert, AppBar, Box, Button, Chip, CircularProgress, CssBaseline, Divider, Paper, Stack, Tab, Tabs, TextField, ThemeProvider, Toolbar, Typography, createTheme, useMediaQuery } from '@mui/material'
import { useEffect, useEffectEvent, useMemo, useRef, useState } from 'react'
import ReactMarkdown from 'react-markdown'
import ArticleHistoryDialog from './ArticleHistoryDialog'
import ArticleSearchDialog from './ArticleSearchDialog'
import ArticleTree, { type ArticleParent, type RevealTarget } from './ArticleTree'
import WorkspacePanel from './WorkspacePanel'
import { createArticle, getArticle, listArticles, restoreArticleRevision, updateArticle, type Article, type ArticlePage, type ArticleRevision } from './articleClient'
import { getReadiness } from './healthClient'
import { ApiError, errorMessage, normalizeError } from './httpClient'
import { usePagedList } from './usePagedList'
import { getWorkspace, listWorkspaces, type Workspace, type WorkspacePage } from './workspaceClient'
import { readWorkspacePreference, rememberWorkspace } from './workspacePreference'

type ConnectionState = 'checking' | 'connected' | 'unavailable'
type EditorMode = 'source' | 'preview'
type Editor = { kind: 'new'; parent: ArticleParent | null } | { kind: 'existing'; article: Article }
type Destination = { kind: 'workspace'; id: string } | { kind: 'article'; id: string; fromSearch?: true }
type Draft = { title: string; contentMarkdown: string }
const emptyDraft: Draft = { title: '', contentMarkdown: '' }

export default function App() {
  const prefersDarkMode = useMediaQuery('(prefers-color-scheme: dark)')
  const theme = useMemo(() => createTheme({
    palette: { mode: prefersDarkMode ? 'dark' : 'light' },
    typography: { fontFamily: 'Inter, ui-sans-serif, system-ui, sans-serif' },
    shape: { borderRadius: 10 },
  }), [prefersDarkMode])
  const [connection, setConnection] = useState<ConnectionState>('checking')
  const directory = usePagedList<Workspace, WorkspacePage>(listWorkspaces)
  const defaultId = directory.firstPage?.defaultWorkspaceId
  const [knownWorkspaces, setKnownWorkspaces] = useState(new Map<string, Workspace>())
  const [scope, setScope] = useState<{ workspaceId: string; roots: ArticlePage; generation: number } | null>(null)
  const [knownArticles, setKnownArticles] = useState(new Map<string, Pick<ArticleRevision, 'title' | 'version'>>())
  const [createdChildren, setCreatedChildren] = useState(new Map<string | null, RevealTarget>())
  const [editor, setEditor] = useState<Editor | null>(null)
  const [draft, setDraft] = useState<Draft>(emptyDraft)
  const [mode, setMode] = useState<EditorMode>('source')
  const [saving, setSaving] = useState(false)
  const [searchOpen, setSearchOpen] = useState(false)
  const [historyOpen, setHistoryOpen] = useState(false)
  const [opening, setOpening] = useState<Destination | null>(null)
  const [saveError, setSaveError] = useState<ApiError | null>(null)
  const [navigationError, setNavigationError] = useState<{ error: ApiError; destination?: Destination } | null>(null)
  const [status, setStatus] = useState('')
  const navigation = useRef<AbortController | null>(null)
  const workspaceGeneration = useRef(0)
  const write = useRef<AbortController | null>(null)
  const initialized = useRef(false)
  const titleInput = useRef<HTMLInputElement>(null)
  const searchButton = useRef<HTMLButtonElement>(null)
  const historyButton = useRef<HTMLButtonElement>(null)
  const [focusRequest, setFocusRequest] = useState<{ target: 'title' | 'search' | 'history' }>()

  const selected = editor?.kind === 'existing' ? editor.article : null
  const original = selected?.currentRevision ?? emptyDraft
  const dirty = editor !== null && (draft.title !== original.title || draft.contentMarkdown !== original.contentMarkdown)
  const editorBusy = saving || opening !== null
  const searchOpening = opening?.kind === 'article' && opening.fromSearch === true
  const failedDestination = navigationError?.destination
  const searchOpenError = failedDestination?.kind === 'article' && failedDestination.fromSearch ? navigationError?.error : undefined
  const workspaces = new Map(directory.items.map((workspace) => [workspace.id, workspace]))
  for (const workspace of knownWorkspaces.values()) workspaces.set(workspace.id, workspace)

  useEffect(() => {
    const controller = new AbortController()
    getReadiness(controller.signal).then(() => {
      if (!controller.signal.aborted) setConnection('connected')
    }).catch(() => {
      if (!controller.signal.aborted) setConnection('unavailable')
    })
    return () => {
      controller.abort()
      navigation.current?.abort()
      write.current?.abort()
    }
  }, [])

  useEffect(() => {
    if (focusRequest?.target === 'title') titleInput.current?.focus()
    if (focusRequest?.target === 'search') searchButton.current?.focus()
    if (focusRequest?.target === 'history') historyButton.current?.focus()
  }, [focusRequest])

  useEffect(() => {
    if (!dirty) return
    const warn = (event: BeforeUnloadEvent) => {
      event.preventDefault()
      event.returnValue = true
    }
    window.addEventListener('beforeunload', warn)
    return () => window.removeEventListener('beforeunload', warn)
  }, [dirty])

  const canNavigate = () => !historyOpen && !write.current && (!dirty || window.confirm(
    'Discard unsaved changes? Cancel to keep editing and save your work.',
  ))

  const adoptArticle = (article: Article, keepDraft = false) => {
    const { title, contentMarkdown, version } = article.currentRevision
    setEditor({ kind: 'existing', article })
    if (!keepDraft) setDraft({ title, contentMarkdown })
    setKnownArticles((current) => new Map(current).set(article.id, { title, version }))
  }

  const navigate = async (destination: Destination) => {
    if (destination.kind === 'article' && scope?.generation !== workspaceGeneration.current) return
    if (destination.kind === 'article' && destination.fromSearch && navigation.current) return
    if (!canNavigate()) return
    navigation.current?.abort()
    const controller = new AbortController()
    navigation.current = controller
    setOpening(destination)
    setNavigationError(null)
    try {
      if (destination.kind === 'workspace') {
        setSearchOpen(false)
        const workspace = await getWorkspace(destination.id, controller.signal)
        if (controller.signal.aborted) return
        const roots = await listArticles(workspace.id, null, null, controller.signal)
        if (controller.signal.aborted) return
        setScope({ workspaceId: workspace.id, roots, generation: ++workspaceGeneration.current })
        setKnownWorkspaces((current) => new Map(current).set(workspace.id, workspace))
        setKnownArticles(new Map())
        setCreatedChildren(new Map())
        setEditor(null)
        setDraft(emptyDraft)
        setMode('source')
        setStatus('')
        rememberWorkspace(workspace.id)
      } else if (scope) {
        const article = await getArticle(scope.workspaceId, destination.id, controller.signal)
        if (controller.signal.aborted || scope.generation !== workspaceGeneration.current) return
        adoptArticle(article)
        setSearchOpen(false)
        setFocusRequest({ target: 'title' })
        setStatus(`Opened revision ${article.currentRevision.version}`)
      }
      setSaveError(null)
    } catch (requestError) {
      if (!controller.signal.aborted) setNavigationError({ error: normalizeError(requestError), destination })
    } finally {
      if (!controller.signal.aborted) {
        navigation.current = null
        setOpening(null)
      }
    }
  }

  const openInitialWorkspace = useEffectEvent((id: string) => {
    if (initialized.current) return
    initialized.current = true
    const preference = readWorkspacePreference()
    if (preference.invalid) {
      setNavigationError({ error: new ApiError('validation', 'The remembered workspace ID is invalid. Choose a workspace to continue.') })
    } else {
      void navigate({ kind: 'workspace', id: preference.id ?? id })
    }
  })
  useEffect(() => {
    // Announce the initial navigation as soon as the server supplies its default workspace.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    if (defaultId) openInitialWorkspace(defaultId)
  }, [defaultId])

  const beginCreate = (parent: ArticleParent | null) => {
    if (!scope || scope.generation !== workspaceGeneration.current || !canNavigate()) return
    navigation.current?.abort()
    navigation.current = null
    setOpening(null)
    setEditor({ kind: 'new', parent })
    setDraft(emptyDraft)
    setSaveError(null)
    setNavigationError(null)
    setStatus('')
    setMode('source')
    setFocusRequest({ target: 'title' })
  }

  const save = async () => {
    if (write.current || navigation.current || historyOpen || !editor || scope?.generation !== workspaceGeneration.current) return
    const controller = new AbortController()
    write.current = controller
    setSaving(true)
    setSaveError(null)
    setStatus('Saving…')
    try {
      const workspaceId = scope.workspaceId
      const article = editor.kind === 'new'
        ? await createArticle(workspaceId, editor.parent?.id ?? null, draft.title, draft.contentMarkdown, controller.signal)
        : await updateArticle(workspaceId, editor.article, draft.title, draft.contentMarkdown, controller.signal)
      if (controller.signal.aborted) return
      adoptArticle(article)
      if (editor.kind === 'new') {
        const path = [...(editor.parent?.path ?? []), article.id]
        setCreatedChildren((current) => {
          const targets = new Map(current)
          for (const [index, id] of path.entries()) {
            targets.set(path[index - 1] ?? null, { id, createdId: article.id })
          }
          return targets
        })
      }
      setStatus(`Saved revision ${article.currentRevision.version}`)
    } catch (requestError) {
      if (controller.signal.aborted) return
      setSaveError(normalizeError(requestError))
      setStatus('Save failed. Your draft is preserved.')
    } finally {
      if (!controller.signal.aborted) {
        write.current = null
        setSaving(false)
      }
    }
  }

  const closeHistory = () => {
    setHistoryOpen(false)
    setFocusRequest({ target: 'history' })
  }

  const restoreRevision = async (source: ArticleRevision, expectedVersion: number) => {
    if (write.current || navigation.current || !selected || scope?.generation !== workspaceGeneration.current) return
    const controller = new AbortController()
    write.current = controller
    setSaving(true)
    try {
      const article = await restoreArticleRevision(selected, source.id, expectedVersion, controller.signal)
      if (controller.signal.aborted) return
      adoptArticle(article, dirty)
      setSaveError(null)
      const result = `Restored revision ${source.version} as revision ${article.currentRevision.version}.`
      setStatus(dirty ? `${result} Your unsaved draft is preserved.` : result)
      closeHistory()
    } finally {
      if (!controller.signal.aborted) {
        write.current = null
        setSaving(false)
      }
    }
  }

  const openArticle = (id: string) => void navigate({ kind: 'article', id })
  const clearSearchOpenError = () => {
    if (searchOpenError) setNavigationError(null)
  }
  const closeSearch = () => {
    if (searchOpening) {
      navigation.current?.abort()
      navigation.current = null
      setOpening(null)
    }
    clearSearchOpenError()
    setSearchOpen(false)
    setFocusRequest({ target: 'search' })
  }
  const selectWorkspace = (id: string) => {
    initialized.current = true
    void navigate({ kind: 'workspace', id })
  }

  return <ThemeProvider theme={theme}>
    <CssBaseline />
    <AppBar position="static" color="transparent" elevation={0} sx={{ borderBottom: 1, borderColor: 'divider' }}>
      <Toolbar>
        <Typography variant="h6" component="h1" sx={{ flexGrow: 1 }}>Knowledge</Typography>
        <Chip icon={connection === 'connected' ? <CloudDoneOutlined /> : <CloudOffOutlined />}
          color={connection === 'connected' ? 'success' : connection === 'checking' ? 'default' : 'error'}
          label={connection === 'checking' ? 'Checking server' : connection === 'connected' ? 'Local workspace ready' : 'Server unavailable'} variant="outlined" />
      </Toolbar>
    </AppBar>
    <Box component="main" sx={{ display: 'grid', gridTemplateColumns: { xs: '1fr', md: '320px minmax(0, 1fr)' }, minHeight: 'calc(100vh - 65px)' }}>
      <Paper component="nav" aria-label="Knowledge tree" square elevation={0}
        sx={{ borderRight: { md: 1 }, borderBottom: { xs: 1, md: 0 }, borderColor: 'divider', p: 2, minWidth: 0 }}>
        <WorkspacePanel activeId={scope?.workspaceId} workspaces={[...workspaces.values()]} locked={saving}
          loading={directory.loading} hasMore={directory.hasMore} failure={directory.failure}
          onSelect={selectWorkspace} onLoadMore={directory.loadMore} onRetry={directory.retry}
          onSaved={(workspace) => setKnownWorkspaces((current) => new Map(current).set(workspace.id, workspace))} />
        {scope && <>
          <Divider sx={{ my: 2 }} />
          <Stack direction="row" alignItems="center" justifyContent="space-between" spacing={1}>
            <Typography variant="h6" component="h2">Articles</Typography>
            <Button startIcon={<AddOutlined />} onClick={() => beginCreate(null)} disabled={saving}>New</Button>
          </Stack>
          <Button ref={searchButton} variant="outlined" fullWidth startIcon={<SearchOutlined />} aria-haspopup="dialog"
            disabled={editorBusy} onClick={() => setSearchOpen(true)} sx={{ my: 1, justifyContent: 'flex-start' }}>Search articles</Button>
          <Box sx={{ maxHeight: { xs: '38vh', md: '70vh' }, overflowY: 'auto' }}>
            <ArticleTree key={scope.generation} workspaceId={scope.workspaceId} roots={scope.roots}
              selectedId={selected?.id} openingId={opening?.kind === 'article' ? opening.id : undefined}
              locked={saving} knownArticles={knownArticles} createdChildren={createdChildren} onOpen={openArticle} onCreate={beginCreate} />
          </Box>
        </>}
      </Paper>
      <Box sx={{ p: { xs: 2, sm: 3, lg: 5 }, minWidth: 0 }}>
        {navigationError && !searchOpenError && <Alert severity="error" sx={{ mb: 2 }}>
          {errorMessage(navigationError.error)}
          <Stack direction="row" flexWrap="wrap" gap={1}>
            {navigationError.destination && <Button color="inherit" disabled={saving} onClick={() => {
              if (navigationError.destination) void navigate(navigationError.destination)
            }}>Retry navigation</Button>}
            {!scope && defaultId && navigationError.destination?.id !== defaultId &&
              <Button color="inherit" onClick={() => selectWorkspace(defaultId)}>Open default workspace</Button>}
          </Stack>
        </Alert>}
        {!editor ? scope && <Stack alignItems="center" justifyContent="center" sx={{ minHeight: 360, textAlign: 'center' }} spacing={2}>
          <ArticleOutlined color="disabled" sx={{ fontSize: 64 }} />
          <Typography variant="h4" component="h2">Select an article</Typography>
          <Button variant="contained" startIcon={<AddOutlined />} onClick={() => beginCreate(null)}>Create article</Button>
        </Stack> : <Stack spacing={2} component="form" onSubmit={(event) => { event.preventDefault(); void save() }}>
          <Stack direction={{ xs: 'column', sm: 'row' }} justifyContent="space-between" gap={2}>
            <Box>
              <Typography variant="h4" component="h2">{editor.kind === 'new' ? 'New article' : 'Edit article'}</Typography>
              {editor.kind === 'new' && editor.parent && <Typography color="text.secondary">Child of {editor.parent.title}</Typography>}
              {selected && <Typography color="text.secondary">Revision {selected.currentRevision.version}</Typography>}
            </Box>
            <Stack direction="row" flexWrap="wrap" gap={1} alignItems="flex-start">
              {selected && <Button ref={historyButton} type="button" variant="outlined" startIcon={<HistoryOutlined />}
                aria-haspopup="dialog" disabled={editorBusy} onClick={() => setHistoryOpen(true)}>Revision history</Button>}
              <Button type="submit" variant="contained" startIcon={saving && !historyOpen ? <CircularProgress size={18} color="inherit" /> : <SaveOutlined />}
                disabled={editorBusy || (editor.kind === 'existing' && !dirty)}>{saving && !historyOpen ? 'Saving' : editor.kind === 'new' ? 'Create' : 'Save'}</Button>
            </Stack>
          </Stack>
          {saveError && <Alert id="article-save-error" severity="error" action={saveError.kind === 'conflict' && selected
            ? <Button color="inherit" startIcon={<RefreshOutlined />} onClick={() => openArticle(selected.id)} disabled={editorBusy}>Reload server version</Button>
            : undefined}>{errorMessage(saveError)}</Alert>}
          <TextField disabled={editorBusy} label="Title" inputRef={titleInput} value={draft.title} required
            slotProps={{ htmlInput: { maxLength: 500, 'aria-describedby': saveError?.errors.title ? 'article-save-error' : undefined } }} error={Boolean(saveError?.errors.title)}
            onChange={(event) => setDraft((current) => ({ ...current, title: event.target.value }))} />
          <Box>
            <Tabs value={mode} onChange={(_, value: EditorMode) => setMode(value)} aria-label="Article content view">
              <Tab value="source" label="Markdown source" /><Tab value="preview" label="Preview" />
            </Tabs>
            {mode === 'source' ? <TextField disabled={editorBusy} label="Markdown source" value={draft.contentMarkdown} multiline minRows={16} maxRows={32}
              fullWidth error={Boolean(saveError?.errors.contentMarkdown)} sx={{ mt: 2 }}
              onChange={(event) => setDraft((current) => ({ ...current, contentMarkdown: event.target.value }))}
              slotProps={{ htmlInput: {
                'aria-describedby': saveError?.errors.contentMarkdown ? 'article-save-error' : undefined,
                style: { fontFamily: 'ui-monospace, SFMono-Regular, Consolas, monospace' },
              } }} />
              : <Paper variant="outlined" aria-label="Markdown preview"
                sx={{ mt: 2, p: 3, minHeight: 400, overflowWrap: 'anywhere', '& pre': { overflowX: 'auto' }, '& img': { maxWidth: '100%' } }}>
                {draft.contentMarkdown ? <ReactMarkdown components={{
                  a: ({ href, title, children }) => <a href={href} title={title} target="_blank" rel="noopener noreferrer">{children}</a>,
                }}>{draft.contentMarkdown}</ReactMarkdown> : <Typography color="text.secondary">Nothing to preview yet.</Typography>}
              </Paper>}
          </Box>
        </Stack>}
      </Box>
    </Box>
    {scope && searchOpen && <ArticleSearchDialog key={scope.generation} workspaceId={scope.workspaceId}
      openingArticle={searchOpening} openError={searchOpenError} onClearOpenError={clearSearchOpenError}
      onOpen={(id) => void navigate({ kind: 'article', id, fromSearch: true })} onClose={closeSearch} />}
    {selected && historyOpen && <ArticleHistoryDialog article={selected} dirty={dirty} restoring={saving}
      onRestore={restoreRevision} onClose={closeHistory} />}
    <Box component="footer" role="status" sx={{ position: 'sticky', bottom: 0, px: 2, py: 1, borderTop: 1, borderColor: 'divider', bgcolor: 'background.paper' }}>
      <Typography variant="body2" color="text.secondary">
        {opening ? opening.kind === 'workspace' ? 'Opening workspace…' : 'Opening article…' : status || 'Ready'}
      </Typography>
    </Box>
  </ThemeProvider>
}
