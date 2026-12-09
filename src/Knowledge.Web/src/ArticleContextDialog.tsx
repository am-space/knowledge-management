import { Alert, Box, Breadcrumbs, Button, Chip, Divider, Stack, Typography } from '@mui/material'
import { useEffect, useEffectEvent, useRef, useState } from 'react'
import { ArticleManagementDialog, ArticleTargetPicker, type ArticleTarget } from './ArticleManagementDialog'
import ArticleRelations from './ArticleRelations'
import { getArticleContext, getArticleRecovery, type Article, type ArticleContext, type ArticleRecoveryState } from './articleClient'
import { articleManagementError, type ChangeArticleStructure, type RunArticleWrite, type StructureChange } from './articleManagement'
import { normalizeError, type ApiError } from './httpClient'

interface ContextProps {
  article: Article
  dirty: boolean
  writing: boolean
  opening: boolean
  openError?: ApiError
  onOpen: (id: string) => void
  onRecovery: () => void
  onObserve: (article: ArticleRecoveryState) => void
  onChange: ChangeArticleStructure
  onWrite: RunArticleWrite
  onClose: () => void
}

interface ContextSnapshot {
  structure: ArticleRecoveryState
  path?: Pick<ArticleContext, 'ancestors' | 'hasMoreAncestors'>
}

async function loadContext(workspaceId: string, id: string, signal: AbortSignal): Promise<ContextSnapshot> {
  let context: ArticleContext
  try {
    context = await getArticleContext(workspaceId, id, signal)
  } catch (error) {
    if (signal.aborted || normalizeError(error).problemType !== 'urn:knowledge:problem:article-not-found') throw error
    const structure = await getArticleRecovery(workspaceId, id, signal)
    if (structure.effectiveStatus === 'archived') return { structure }
    context = await getArticleContext(workspaceId, id, signal)
  }
  const { article, ancestors, hasMoreAncestors } = context
  return { structure: { ...article, effectiveStatus: 'active' }, path: { ancestors, hasMoreAncestors } }
}

export default function ArticleContextDialog({ onClose, ...props }: ContextProps) {
  const [attempt, setAttempt] = useState(0)
  const [notice, setNotice] = useState('')
  const noticeRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (notice) noticeRef.current?.focus()
  }, [notice])
  return <ArticleManagementDialog title="Article context" writing={props.writing} onClose={onClose}>
    {notice && <Alert ref={noticeRef} tabIndex={-1} severity="success" role="status" sx={{ mb: 2 }}>{notice}</Alert>}
    <Box sx={{ display: 'flex', justifyContent: 'flex-end' }}>
      <Button disabled={props.opening || props.writing} onClick={() => {
        setNotice('')
        setAttempt((current) => current + 1)
      }}>Refresh context</Button>
    </Box>
    <ContextContent key={attempt} {...props} onChanged={(message) => {
      setNotice(message)
      setAttempt((current) => current + 1)
    }} />
  </ArticleManagementDialog>
}

function ContextContent({ article, dirty, writing, opening, openError, onOpen, onRecovery, onObserve, onChange, onWrite,
  onChanged }: Omit<ContextProps, 'onClose'> & { onChanged: (message: string) => void }) {
  const [snapshot, setSnapshot] = useState<ContextSnapshot>()
  const [loadError, setLoadError] = useState<ApiError>()
  const [actionError, setActionError] = useState<{ error: ApiError; moving: boolean }>()
  const [parent, setParent] = useState<ArticleTarget | null>(null)
  const [moving, setMoving] = useState(false)
  const { workspaceId, id, currentRevision } = article
  const observe = useEffectEvent(onObserve)

  useEffect(() => {
    const controller = new AbortController()
    void loadContext(workspaceId, id, controller.signal).then((view) => {
      if (controller.signal.aborted) return
      setSnapshot(view)
      observe(view.structure)
    }).catch((error: unknown) => {
      if (!controller.signal.aborted) setLoadError(normalizeError(error))
    })
    return () => controller.abort()
  }, [workspaceId, id])

  const change = async (structure: ArticleRecoveryState, operation: StructureChange, message: string) => {
    setActionError(undefined)
    try {
      await onChange(structure, operation)
      onChanged(message)
    } catch (error) {
      setActionError({ error: normalizeError(error), moving: 'parentId' in operation })
    }
  }

  const disabled = writing || opening
  const stale = actionError?.error.problemType === 'urn:knowledge:problem:structure-conflict'
  const archived = snapshot?.structure.effectiveStatus === 'archived'
  const inherited = archived && snapshot.structure.status === 'active'
  const structure = snapshot?.structure
  const draftNote = dirty ? ' Your unsaved draft will stay in the editor.' : ''

  return <Stack spacing={2}>
    <Stack direction="row" alignItems="center" flexWrap="wrap" gap={1}>
      <Chip label={`Revision ${currentRevision.version}`} variant="outlined" />
      {snapshot && <Chip label={inherited ? 'Archived by ancestor' : archived ? 'Archived' : 'Active'}
        color={archived ? 'warning' : 'default'} variant="outlined" />}
    </Stack>
    {!snapshot && !loadError && <Typography role="status">Loading article context…</Typography>}
    {loadError && <Alert severity="error">{articleManagementError(loadError)}</Alert>}
    {snapshot?.path && <Breadcrumbs aria-label="Article path" maxItems={6} sx={{ overflowWrap: 'anywhere' }}>
      {snapshot.path.hasMoreAncestors ? <Typography color="text.secondary">Earlier ancestors</Typography>
        : <Typography color="text.secondary">Workspace root</Typography>}
      {snapshot.path.ancestors.map((ancestor) => <Button key={ancestor.id} size="small" disabled={disabled}
        sx={{ textAlign: 'left', overflowWrap: 'anywhere' }} onClick={() => onOpen(ancestor.id)}>{ancestor.title}</Button>)}
      <Typography aria-current="page">{currentRevision.title}</Typography>
    </Breadcrumbs>}
    {openError && <Alert severity="error">{articleManagementError(openError)} Choose an article to try opening it again.</Alert>}
    {writing && <Typography role="status">Updating article…</Typography>}
    {opening && <Typography role="status">Opening article…</Typography>}
    {structure && <>
      {archived ? <Alert severity="info">{inherited
        ? 'Restore an archived ancestor before this article becomes available.'
        : 'This article is archived. Restore its ancestors first if they are also archived.'}</Alert> : null}
      {actionError && <Alert severity="error">{articleManagementError(actionError.error,
        actionError.moving ? 'The article or destination is unavailable. Choose another parent or refresh context.' : undefined)}</Alert>}
      <Stack direction="row" flexWrap="wrap" gap={1}>
        {!archived && <>
          <Button aria-expanded={moving} disabled={disabled || stale} onClick={() => setMoving((current) => !current)}>Move article</Button>
          <Button color="warning" disabled={disabled || stale} onClick={() => {
            if (window.confirm(`Archive “${currentRevision.title}” and hide its descendants?${draftNote}`)) {
              void change(structure, { status: 'archived' }, 'Article archived.')
            }
          }}>Archive article</Button>
        </>}
        {archived && structure.status === 'archived' && <Button disabled={disabled || stale} onClick={() => {
          if (window.confirm(`Restore “${currentRevision.title}”?${draftNote}`)) {
            void change(structure, { status: 'active' }, 'Article restored.')
          }
        }}>Restore article</Button>}
        {archived && <Button disabled={disabled} onClick={onRecovery}>Open article recovery</Button>}
      </Stack>
      {!archived && moving && <Box sx={{ border: 1, borderColor: 'divider', borderRadius: 1, p: 1.5 }}>
        <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1} alignItems={{ sm: 'flex-start' }}>
          <ArticleTargetPicker workspaceId={workspaceId} excludeId={id} label="Choose new parent" target={parent}
            disabled={disabled || stale} onSelect={setParent} />
          <Button variant="outlined" disabled={disabled || stale || !parent || parent.id === structure.parentId} onClick={() => {
            if (parent) void change(structure, { parentId: parent.id }, 'Article moved.')
          }}>Move to selected parent</Button>
          <Button disabled={disabled || stale || structure.parentId === null}
            onClick={() => void change(structure, { parentId: null }, 'Article moved to the workspace root.')}>Move to workspace root</Button>
        </Stack>
      </Box>}
      {!archived && snapshot.path && <>
        <Divider />
        <ArticleRelations article={structure} disabled={disabled} onOpen={onOpen} onWrite={onWrite} />
      </>}
    </>}
  </Stack>
}
