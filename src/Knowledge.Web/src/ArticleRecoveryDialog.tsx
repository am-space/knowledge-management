import { Alert, Box, Breadcrumbs, Button, Chip, Stack, Typography } from '@mui/material'
import { useCallback, useEffect, useRef, useState } from 'react'
import { ArticleManagementDialog, type ArticleTarget } from './ArticleManagementDialog'
import { getArticleRecovery, listArticleRecovery, type ArticleRecoverySummary, type ArticleStatus } from './articleClient'
import { articleManagementError, type ChangeArticleStructure } from './articleManagement'
import { normalizeError, type ApiError, type Page } from './httpClient'
import { usePagedList } from './usePagedList'

interface RecoveryProps {
  workspaceId: string
  writing: boolean
  onChange: ChangeArticleStructure
  onClose: () => void
}

interface RecoveryPage extends Page<ArticleRecoverySummary> {
  parentStatus?: ArticleStatus
}

export default function ArticleRecoveryDialog({ workspaceId, writing, onChange, onClose }: RecoveryProps) {
  const [path, setPath] = useState<ArticleTarget[]>([])
  const [attempt, setAttempt] = useState(0)
  const [notice, setNotice] = useState('')
  const refreshButton = useRef<HTMLButtonElement>(null)
  const noticeRef = useRef<HTMLDivElement>(null)
  const parentId = path.at(-1)?.id ?? null
  useEffect(() => {
    if (notice) noticeRef.current?.focus()
  }, [notice])
  const browse = (next: ArticleTarget[]) => {
    refreshButton.current?.focus()
    setNotice('')
    setPath(next)
  }

  return <ArticleManagementDialog title="Article recovery" writing={writing} onClose={onClose}>
    <Stack spacing={2}>
      <Stack direction="row" justifyContent="space-between" alignItems="center" flexWrap="wrap" gap={1}>
        <Breadcrumbs aria-label="Recovery path" sx={{ overflowWrap: 'anywhere' }}>
          {path.length ? <Button disabled={writing} onClick={() => browse([])}>Workspace root</Button>
            : <Typography aria-current="page">Workspace root</Typography>}
          {path.map((item, index) => item.id === parentId
            ? <Typography key={item.id} aria-current="page">{item.title}</Typography>
            : <Button key={item.id} disabled={writing} onClick={() => browse(path.slice(0, index + 1))}>{item.title}</Button>)}
        </Breadcrumbs>
        <Button ref={refreshButton} disabled={writing} onClick={() => {
          setNotice('')
          setAttempt((current) => current + 1)
        }}>Refresh recovery</Button>
      </Stack>
      {notice && <Alert ref={noticeRef} tabIndex={-1} severity="success" role="status">{notice}</Alert>}
      <RecoveryBranch key={`${parentId ?? 'root'}/${attempt}`} workspaceId={workspaceId} parentId={parentId} writing={writing}
        onBrowse={(target) => browse([...path, target])} onRestore={async (article) => {
          setNotice('')
          await onChange(article, { status: 'active' })
          setNotice(`Restored “${article.title}”.`)
          setAttempt((current) => current + 1)
        }} />
    </Stack>
  </ArticleManagementDialog>
}

function RecoveryBranch({ workspaceId, parentId, writing, onBrowse, onRestore }: {
  workspaceId: string
  parentId: string | null
  writing: boolean
  onBrowse: (article: ArticleTarget) => void
  onRestore: (article: ArticleRecoverySummary) => Promise<void>
}) {
  const fetchPage = useCallback(async (cursor: string | null, signal: AbortSignal): Promise<RecoveryPage> => {
    if (cursor === null && parentId !== null) {
      const [page, parent] = await Promise.all([
        listArticleRecovery(workspaceId, parentId, null, signal), getArticleRecovery(workspaceId, parentId, signal),
      ])
      return { ...page, parentStatus: parent.effectiveStatus }
    }
    return listArticleRecovery(workspaceId, parentId, cursor, signal)
  }, [workspaceId, parentId])
  const page = usePagedList<ArticleRecoverySummary, RecoveryPage>(fetchPage)
  const [failure, setFailure] = useState<ApiError>()
  const blocked = page.firstPage?.parentStatus === 'archived'
  const stale = failure?.problemType === 'urn:knowledge:problem:structure-conflict'

  const restore = async (item: ArticleRecoverySummary) => {
    if (!window.confirm(`Restore “${item.title}”?`)) return
    setFailure(undefined)
    try { await onRestore(item) }
    catch (error) { setFailure(normalizeError(error)) }
  }

  return <>
    {blocked && <Alert severity="info">Restore an archived ancestor before restoring articles in this branch.</Alert>}
    {failure && <Alert severity="error">{articleManagementError(failure)}</Alert>}
    {writing && <Typography role="status">Restoring article…</Typography>}
    {page.loading && <Typography role="status">Loading recovery articles…</Typography>}
    {!page.loading && !page.failure && page.items.length === 0 && <Typography color="text.secondary">No articles in this branch.</Typography>}
    {page.items.length > 0 && <Stack component="ul" aria-label="Recovery articles" spacing={1} sx={{ listStyle: 'none', p: 0, m: 0 }}>
      {page.items.map((item) => <Stack key={item.id} component="li" direction={{ xs: 'column', sm: 'row' }}
        justifyContent="space-between" gap={1} sx={{ border: 1, borderColor: 'divider', borderRadius: 1, p: 1.5 }}>
        <Box sx={{ minWidth: 0, overflowWrap: 'anywhere' }}>
          <Typography sx={{ fontWeight: 600 }}>{item.title}</Typography>
          <Typography color="text.secondary" variant="body2">Revision {item.currentRevisionVersion}</Typography>
        </Box>
        <Stack direction="row" alignItems="center" flexWrap="wrap" gap={1}>
          <Chip size="small" variant="outlined" color={item.effectiveStatus === 'archived' ? 'warning' : 'default'}
            label={item.status === 'archived' ? 'Archived' : item.effectiveStatus === 'archived' ? 'Archived by ancestor' : 'Active'} />
          {item.hasChildren && <Button disabled={writing} aria-label={`Browse children of ${item.title}`}
            onClick={() => onBrowse({ id: item.id, title: item.title })}>Browse children</Button>}
          {item.status === 'archived' && <Button disabled={blocked || stale || writing} aria-label={`Restore ${item.title}`}
            onClick={() => void restore(item)}>Restore</Button>}
        </Stack>
      </Stack>)}
    </Stack>}
    {page.failure && <Alert severity="error" action={<Button disabled={writing} color="inherit" onClick={page.retry}>
      {page.failure.errors.cursor ? 'Refresh list' : 'Retry recovery'}</Button>}>{articleManagementError(page.failure)}</Alert>}
    {page.hasMore && !page.failure && <Box><Button disabled={writing || page.loading} onClick={page.loadMore}>Load more recovery articles</Button></Box>}
  </>
}
