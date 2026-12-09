import SearchOutlined from '@mui/icons-material/SearchOutlined'
import { Alert, Box, Button, Dialog, DialogContent, DialogTitle, List, ListItemButton, Stack, TextField, Typography, useMediaQuery, useTheme } from '@mui/material'
import { useCallback, useEffect, useId, useRef, useState, type KeyboardEvent, type RefObject } from 'react'
import { searchArticles, type ArticleSearchHit, type ArticleSearchPage } from './articleClient'
import { errorMessage, type ApiError } from './httpClient'
import { usePagedList } from './usePagedList'

interface SearchProps {
  workspaceId: string
  title?: string
  excludeId?: string
  restoreFocus?: boolean
  openingArticle: boolean
  openError?: ApiError
  onClearOpenError?: () => void
  onOpen: (hit: ArticleSearchHit) => void
  onClose: () => void
}

export default function ArticleSearchDialog({ workspaceId, title = 'Search articles', excludeId, restoreFocus = false,
  openingArticle, openError, onClearOpenError, onOpen, onClose }: SearchProps) {
  const [query, setQuery] = useState('')
  const [submitted, setSubmitted] = useState<{ query: string; attempt: number } | null>(null)
  const queryInput = useRef<HTMLInputElement>(null)
  const resultList = useRef<HTMLUListElement>(null)
  const titleId = useId()
  const theme = useTheme()
  const fullScreen = useMediaQuery(theme.breakpoints.down('sm'))

  const moveFocus = (event: KeyboardEvent) => {
    if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return
    const buttons = Array.from(resultList.current?.querySelectorAll('button') ?? [])
    const index = buttons.findIndex((button) => button === event.target)
    const next = index + (event.key === 'ArrowDown' ? 1 : -1)
    const field = index === 0 && next < 0 ? queryInput.current : buttons[next]
    if (field) {
      event.preventDefault()
      field.focus()
    }
  }

  return <Dialog open disableRestoreFocus={!restoreFocus} fullWidth fullScreen={fullScreen} maxWidth="sm" aria-labelledby={titleId}
    slotProps={restoreFocus ? { transition: { onEntered: () => queryInput.current?.focus() } } : undefined} onClose={onClose}>
    <Stack direction="row" justifyContent="space-between" alignItems="center" sx={{ pr: 2 }}>
      <DialogTitle id={titleId}>{title}</DialogTitle>
      <Button onClick={onClose}>Close</Button>
    </Stack>
    <DialogContent dividers>
      <Stack component="form" direction={{ xs: 'column', sm: 'row' }} spacing={1} onSubmit={(event) => {
        event.preventDefault()
        if (!query.trim() || openingArticle) return
        onClearOpenError?.()
        setSubmitted((current) => ({ query: query.trim(), attempt: (current?.attempt ?? 0) + 1 }))
      }}>
        <TextField autoFocus fullWidth inputRef={queryInput} label="Title or Markdown" size="small"
          value={query} slotProps={{ htmlInput: { maxLength: 200, readOnly: openingArticle } }}
          onKeyDown={(event) => { if (event.key === 'ArrowDown') moveFocus(event) }}
          onChange={(event) => {
            onClearOpenError?.()
            setQuery(event.target.value)
            setSubmitted(null)
          }} />
        <Button type="submit" variant="contained" startIcon={<SearchOutlined />} disabled={!query.trim() || openingArticle}>Search</Button>
      </Stack>
      {openError && <Alert severity="error" sx={{ mt: 2 }}>{errorMessage(openError)} Choose a result to try opening it again.</Alert>}
      {submitted && <SearchResults key={submitted.attempt} workspaceId={workspaceId} query={submitted.query} excludeId={excludeId}
        openingArticle={openingArticle} onOpen={onOpen} resultList={resultList} moveFocus={moveFocus} />}
    </DialogContent>
  </Dialog>
}

interface ResultsProps {
  workspaceId: string
  query: string
  excludeId?: string
  openingArticle: boolean
  onOpen: (hit: ArticleSearchHit) => void
  resultList: RefObject<HTMLUListElement | null>
  moveFocus: (event: KeyboardEvent) => void
}

function SearchResults({ workspaceId, query, excludeId, openingArticle, onOpen, resultList, moveFocus }: ResultsProps) {
  const fetchPage = useCallback((cursor: string | null, signal: AbortSignal) =>
    searchArticles(workspaceId, query, cursor, signal), [workspaceId, query])
  const page = usePagedList<ArticleSearchHit, ArticleSearchPage>(fetchPage)
  const status = useRef<HTMLParagraphElement>(null)
  const pageAction = useRef<HTMLButtonElement>(null)
  const nextFocusIndex = useRef<number | null>(null)
  const excerptId = useId()
  const items = page.items.filter((hit) => hit.id !== excludeId)
  const count = items.length
  let message = page.failure ? '' : 'No articles match this search.'
  if (count > 0) message = `${count} ${count === 1 ? 'result' : 'results'} loaded`
  if (page.loading) message = count > 0 ? 'Loading more results…' : 'Searching…'
  if (openingArticle) message = 'Opening article…'

  useEffect(() => {
    const index = nextFocusIndex.current
    if (page.loading || index === null) return
    nextFocusIndex.current = null
    if (status.current?.ownerDocument.activeElement !== status.current) return
    const target = resultList.current?.querySelectorAll('button')[index] ?? pageAction.current
    target?.focus()
  }, [count, page.loading, resultList])

  const requestPage = (load: () => void, focusIndex: number) => {
    nextFocusIndex.current = focusIndex
    status.current?.focus({ preventScroll: true })
    load()
  }

  return <Box sx={{ mt: 2 }}>
    <Typography ref={status} role="status" tabIndex={-1} variant="body2" color="text.secondary">
      {message}
    </Typography>
    {count > 0 && <List ref={resultList} aria-label="Search results" onKeyDown={moveFocus} disablePadding sx={{ mt: 1 }}>
      {items.map((hit) => <Box component="li" key={hit.id} sx={{ mb: 0.5 }}>
        <ListItemButton component="button" type="button" aria-label={`${hit.title}, revision ${hit.revisionVersion}`}
          aria-describedby={`${excerptId}-${hit.id}`} aria-disabled={openingArticle}
          onClick={() => { if (!openingArticle) onOpen(hit) }}
          sx={{ width: '100%', display: 'block', borderRadius: 1, overflowWrap: 'anywhere',
            '&.Mui-focusVisible': { outline: '2px solid', outlineColor: 'primary.main', outlineOffset: '-2px' } }}>
          <Typography component="span" sx={{ display: 'block', fontWeight: 600 }}>{hit.title}</Typography>
          <Typography component="span" id={`${excerptId}-${hit.id}`} variant="body2" color="text.secondary"
            sx={{ display: 'block', whiteSpace: 'pre-wrap' }}>{hit.excerpt}</Typography>
          <Typography component="span" variant="caption" color="text.secondary">Revision {hit.revisionVersion}</Typography>
        </ListItemButton>
      </Box>)}
    </List>}
    {page.failure ? <Alert severity="error" sx={{ mt: 1 }}>
      {errorMessage(page.failure)}
      <Box><Button ref={pageAction} color="inherit" disabled={openingArticle}
        onClick={() => requestPage(page.retry, page.failure?.errors.cursor ? 0 : count)}>
        {page.failure.errors.cursor ? 'Refresh results' : 'Retry search'}
      </Button></Box>
    </Alert> : page.hasMore && <Button ref={pageAction} disabled={page.loading || openingArticle}
      onClick={() => requestPage(page.loadMore, count)}>Load more results</Button>}
  </Box>
}
