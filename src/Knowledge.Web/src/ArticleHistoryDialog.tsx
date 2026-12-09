import { Alert, Box, Button, Dialog, DialogContent, DialogTitle, Paper, Stack, TextField, Typography, useMediaQuery, useTheme } from '@mui/material'
import { useCallback, useEffect, useId, useRef, useState } from 'react'
import { listArticleRevisions, type Article, type ArticleRevision, type ArticleRevisionPage } from './articleClient'
import { errorMessage, normalizeError, type ApiError } from './httpClient'
import { usePagedList } from './usePagedList'

interface HistoryProps {
  article: Article
  dirty: boolean
  restoring: boolean
  onRestore: (revision: ArticleRevision, expectedVersion: number) => Promise<void>
  onClose: () => void
}

export default function ArticleHistoryDialog({ onClose, ...history }: HistoryProps) {
  const [refreshAttempt, setRefreshAttempt] = useState(0)
  const titleId = useId()
  const closeButton = useRef<HTMLButtonElement>(null)
  const theme = useTheme()
  const fullScreen = useMediaQuery(theme.breakpoints.down('sm'))

  return <Dialog open disableRestoreFocus fullWidth fullScreen={fullScreen} maxWidth="lg" aria-labelledby={titleId}
    onClose={() => { if (!history.restoring) onClose() }}>
    <Stack direction="row" justifyContent="space-between" alignItems="center" sx={{ pr: 2 }}>
      <DialogTitle id={titleId}>Revision history</DialogTitle>
      <Button ref={closeButton} autoFocus disabled={history.restoring} onClick={onClose}>Close</Button>
    </Stack>
    <DialogContent dividers>
      <RevisionHistory key={refreshAttempt} {...history} onRefresh={() => {
        closeButton.current?.focus()
        setRefreshAttempt((current) => current + 1)
      }} />
    </DialogContent>
  </Dialog>
}

function RevisionHistory({ article, dirty, restoring, onRestore, onRefresh }: Omit<HistoryProps, 'onClose'> & {
  onRefresh: () => void
}) {
  const fetchPage = useCallback((cursor: string | null, signal: AbortSignal) =>
    listArticleRevisions(article, cursor, signal), [article])
  const page = usePagedList<ArticleRevision, ArticleRevisionPage>(fetchPage)
  const [selectedId, setSelectedId] = useState('')
  const [comparisonId, setComparisonId] = useState('')
  const [restoreError, setRestoreError] = useState<ApiError>()
  const selectionId = useId()
  const comparisonFieldId = useId()
  const selector = useRef<HTMLSelectElement>(null)
  const status = useRef<HTMLParagraphElement>(null)
  const pageButton = useRef<HTMLButtonElement>(null)
  const errorAlert = useRef<HTMLDivElement>(null)

  const inspected = page.items.find((revision) => revision.id === selectedId) ?? page.items[0]
  const comparison = page.items.find((revision) => revision.id === comparisonId && revision.id !== inspected?.id)
  const expectedVersion = page.firstPage?.items[0]?.version
  const stale = restoreError?.kind === 'conflict'

  useEffect(() => {
    if (!page.loading && status.current?.ownerDocument.activeElement === status.current) {
      (pageButton.current ?? selector.current)?.focus()
    }
  }, [page.loading])

  useEffect(() => {
    if (restoreError) errorAlert.current?.focus()
  }, [restoreError])

  const restore = async (revision: ArticleRevision, version: number) => {
    const draftNote = dirty ? ' Your unsaved draft will stay in the editor.' : ''
    if (!window.confirm(`Restore revision ${revision.version} as a new revision after revision ${version}?${draftNote}`)) return
    setRestoreError(undefined)
    status.current?.focus({ preventScroll: true })
    try {
      await onRestore(revision, version)
    } catch (error) {
      setRestoreError(normalizeError(error))
    }
  }

  let message = ''
  if (restoring) message = 'Restoring revision…'
  else if (page.loading) message = inspected ? 'Loading more revisions…' : 'Loading revision history…'
  else if (!inspected && !page.failure) message = 'No revisions found.'
  else if (inspected) message = `${page.items.length} ${page.items.length === 1 ? 'revision' : 'revisions'} loaded`

  return <Stack spacing={2}>
    <Typography ref={status} role="status" tabIndex={-1} variant="body2" color="text.secondary">{message}</Typography>
    {inspected && <>
      <Stack direction={{ xs: 'column', sm: 'row' }} spacing={2}>
        <TextField select id={selectionId} label="Revision to inspect" fullWidth size="small" inputRef={selector}
          value={inspected.id} disabled={restoring}
          slotProps={{ select: { native: true }, inputLabel: { shrink: true } }}
          onChange={(event) => {
            setSelectedId(event.target.value)
            if (event.target.value === comparisonId) setComparisonId('')
            if (!stale) setRestoreError(undefined)
          }}>
          {page.items.map((revision) => <option key={revision.id} value={revision.id}>Revision {revision.version}</option>)}
        </TextField>
        <TextField select id={comparisonFieldId} label="Compare with" fullWidth size="small"
          value={comparison?.id ?? ''} disabled={restoring || page.items.length < 2}
          slotProps={{ select: { native: true }, inputLabel: { shrink: true } }}
          onChange={(event) => setComparisonId(event.target.value)}>
          <option value="">Choose a revision</option>
          {page.items.filter((revision) => revision.id !== inspected.id).map((revision) =>
            <option key={revision.id} value={revision.id}>Revision {revision.version}</option>)}
        </TextField>
      </Stack>
    </>}
    {page.failure && <Alert severity="error">{errorMessage(page.failure)}</Alert>}
    {(page.failure || page.hasMore) && <Box>
      <Button ref={pageButton} disabled={page.loading || restoring} onClick={() => {
        status.current?.focus({ preventScroll: true })
        if (page.failure) page.retry()
        else page.loadMore()
      }}>{page.failure ? page.failure.errors.cursor ? 'Refresh revisions' : 'Retry history' : 'Load more revisions'}</Button>
    </Box>}
    {inspected && <>
      {comparison && <Typography role="status" variant="body2">
        {inspected.title === comparison.title ? 'Titles are identical.' : 'Titles differ.'}{' '}
        {inspected.contentMarkdown === comparison.contentMarkdown ? 'Markdown is identical.' : 'Markdown differs.'}
      </Typography>}
      <Box sx={{ display: 'grid', gap: 2,
        gridTemplateColumns: comparison ? { xs: 'minmax(0, 1fr)', md: 'repeat(2, minmax(0, 1fr))' } : 'minmax(0, 1fr)' }}>
        <RevisionDetails revision={inspected} />
        {comparison && <RevisionDetails revision={comparison} />}
      </Box>
      {restoreError && <Alert ref={errorAlert} tabIndex={-1} severity="error">
        {stale ? <>
          {restoreError.currentRevisionVersion ? `The server is now at revision ${restoreError.currentRevisionVersion}. `
            : 'This article changed on the server. '}
          {dirty && 'Your draft is preserved. '}Refresh history before confirming another restore.
          <Box><Button color="inherit" onClick={onRefresh}>Refresh history</Button></Box>
        </> : restoreError.problemType === 'urn:knowledge:problem:revision-not-found'
          ? 'Revision not found.' : errorMessage(restoreError)}
      </Alert>}
      {expectedVersion !== undefined && inspected.version < expectedVersion && <Box>
        <Button variant="contained" disabled={restoring || stale || page.loading}
          onClick={() => void restore(inspected, expectedVersion)}>Restore revision {inspected.version}</Button>
      </Box>}
    </>}
  </Stack>
}

function RevisionDetails({ revision }: { revision: ArticleRevision }) {
  const headingId = useId()
  return <Paper variant="outlined" component="section" aria-labelledby={headingId} sx={{ p: 2, overflowWrap: 'anywhere' }}>
    <Typography id={headingId} component="h3" variant="subtitle1">Revision {revision.version}</Typography>
    <Typography sx={{ fontWeight: 600, whiteSpace: 'pre-wrap' }}>{revision.title}</Typography>
    <Typography variant="body2" color="text.secondary">
      <time dateTime={revision.createdAt}>{new Date(revision.createdAt).toLocaleString()}</time>
    </Typography>
    <Typography variant="body2" color="text.secondary">Author {revision.createdBy}</Typography>
    {revision.contentMarkdown === '' && <Typography sx={{ mt: 2 }} color="text.secondary">Markdown is empty.</Typography>}
    <Box component="pre" role="region" aria-label={`Markdown for revision ${revision.version}`} tabIndex={0}
      sx={{ bgcolor: 'action.hover', borderRadius: 1, p: 1.5, mb: 0, maxHeight: '40vh', overflow: 'auto',
        fontFamily: 'ui-monospace, SFMono-Regular, Consolas, monospace' }}>{revision.contentMarkdown}</Box>
  </Paper>
}
