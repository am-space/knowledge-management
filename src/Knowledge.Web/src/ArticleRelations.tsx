import { Alert, Box, Button, Divider, Stack, TextField, Typography } from '@mui/material'
import { useCallback, useEffect, useId, useRef, useState } from 'react'
import { ArticleTargetPicker, type ArticleTarget } from './ArticleManagementDialog'
import { createArticleRelation, getArticle, listArticleRelations, removeArticleRelation,
  type ArticleRelation, type ArticleRelationType, type ArticleStructure } from './articleClient'
import { articleManagementError, type RunArticleWrite } from './articleManagement'
import { normalizeError, type ApiError, type Page } from './httpClient'
import { usePagedList } from './usePagedList'

const relationLabels: Record<ArticleRelationType, string> = {
  relates_to: 'Relates to',
  depends_on: 'Depends on',
  supersedes: 'Supersedes',
}

function relationLabel(relation: ArticleRelation) {
  if (relation.direction !== 'incoming') return relationLabels[relation.type]
  if (relation.type === 'depends_on') return 'Required by'
  return 'Superseded by'
}

interface RelationActions {
  disabled: boolean
  onOpen: (id: string) => void
  onRemove: (id: string, label: string, title: string) => void
}

export default function ArticleRelations({ article, disabled, onOpen, onWrite }: {
  article: ArticleStructure
  disabled: boolean
  onOpen: (id: string) => void
  onWrite: RunArticleWrite
}) {
  const [attempt, setAttempt] = useState(0)
  const [target, setTarget] = useState<ArticleTarget | null>(null)
  const [type, setType] = useState<ArticleRelationType>('relates_to')
  const [failure, setFailure] = useState<ApiError>()
  const [status, setStatus] = useState('')
  const heading = useRef<HTMLHeadingElement>(null)
  const headingId = useId()
  const typeId = useId()

  const change = async (target: ArticleTarget | null, relationId?: string) => {
    setFailure(undefined)
    setStatus('Updating relations…')
    try {
      if (relationId) await onWrite((signal) => removeArticleRelation(article.workspaceId, relationId, signal))
      else if (target) {
        await onWrite((signal) => createArticleRelation(article, target.id, type, signal))
        setTarget(null)
      }
      heading.current?.focus()
      setAttempt((current) => current + 1)
      setStatus(relationId ? 'Relation removed.' : 'Relation created.')
    } catch (error) {
      setStatus('')
      setFailure(normalizeError(error))
    }
  }

  return <Stack component="section" aria-labelledby={headingId} spacing={1.5}>
    <Stack direction="row" justifyContent="space-between" alignItems="center" flexWrap="wrap" gap={1}>
      <Typography id={headingId} ref={heading} tabIndex={-1} component="h3" variant="h6">Related articles</Typography>
      <Button disabled={disabled} onClick={() => {
        setFailure(undefined)
        setStatus('')
        setAttempt((current) => current + 1)
      }}>Refresh relations</Button>
    </Stack>
    <RelationList key={attempt} workspaceId={article.workspaceId} id={article.id} disabled={disabled} onOpen={onOpen}
      onRemove={(id, label, title) => {
        if (window.confirm(`Remove “${label} ${title}”?`)) void change(null, id)
      }} />
    <Divider />
    <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1} alignItems={{ sm: 'flex-start' }}>
      <TextField select id={typeId} label="Relation type" value={type} size="small" disabled={disabled}
        slotProps={{ select: { native: true }, inputLabel: { shrink: true } }}
        onChange={(event) => setType(event.target.value as ArticleRelationType)}>
        {Object.entries(relationLabels).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </TextField>
      <ArticleTargetPicker workspaceId={article.workspaceId} excludeId={article.id} label="Choose related article"
        target={target} disabled={disabled} onSelect={setTarget} />
      <Button variant="outlined" disabled={!target || disabled} onClick={() => void change(target)}>Create relation</Button>
    </Stack>
    {status && <Typography role="status" variant="body2">{status}</Typography>}
    {failure && <Alert severity="error">{articleManagementError(failure, 'The related article is unavailable. Choose another article.')}</Alert>}
  </Stack>
}

function RelationList({ workspaceId, id, ...actions }: RelationActions & { workspaceId: string; id: string }) {
  const fetchPage = useCallback((cursor: string | null, signal: AbortSignal) =>
    listArticleRelations(workspaceId, id, cursor, signal), [workspaceId, id])
  const page = usePagedList<ArticleRelation, Page<ArticleRelation>>(fetchPage)
  const related = new Map<string, ArticleRelation[]>()
  for (const relation of page.items) {
    const neighbor = relation.sourceId === id ? relation.targetId : relation.sourceId
    const links = related.get(neighbor)
    if (links) links.push(relation)
    else related.set(neighbor, [relation])
  }
  return <>
    {page.items.length > 0 && <Stack component="ul" spacing={1} sx={{ listStyle: 'none', p: 0, m: 0 }}>
      {[...related].map(([neighbor, relations]) => <RelatedArticle key={neighbor} workspaceId={workspaceId}
        id={neighbor} relations={relations} {...actions} />)}
    </Stack>}
    {page.loading && <Typography role="status" variant="body2">Loading relations…</Typography>}
    {!page.loading && !page.failure && page.items.length === 0 && <Typography color="text.secondary">No related articles.</Typography>}
    {page.failure && <Alert severity="error" action={<Button color="inherit" disabled={actions.disabled} onClick={page.retry}>
      {page.failure.errors.cursor ? 'Refresh list' : 'Retry relations'}</Button>}>{articleManagementError(page.failure)}</Alert>}
    {page.hasMore && !page.failure && <Box><Button disabled={page.loading || actions.disabled} onClick={page.loadMore}>Load more relations</Button></Box>}
  </>
}

function RelatedArticle({ workspaceId, id, relations, disabled, onOpen, onRemove }: RelationActions & {
  workspaceId: string; id: string; relations: ArticleRelation[]
}) {
  const [title, setTitle] = useState<string | null>()
  useEffect(() => {
    const controller = new AbortController()
    void getArticle(workspaceId, id, controller.signal).then((article) => {
      if (!controller.signal.aborted) setTitle(article.currentRevision.title)
    }).catch(() => {
      if (!controller.signal.aborted) setTitle(null)
    })
    return () => controller.abort()
  }, [workspaceId, id])

  const name = title ?? `Article ${id}`
  return <Box component="li" sx={{ border: 1, borderColor: 'divider', borderRadius: 1, px: 1, py: 0.5 }}>
    <Button disabled={disabled} onClick={() => onOpen(id)} sx={{ textAlign: 'left', overflowWrap: 'anywhere' }}>{name}</Button>
    <Stack component="ul" sx={{ listStyle: 'none', p: 0, m: 0 }}>
      {relations.map((relation) => {
        const label = relationLabel(relation)
        return <Stack component="li" key={relation.id} direction="row" alignItems="center" justifyContent="space-between" gap={1} sx={{ pl: 1 }}>
          <Typography variant="body2">{label}</Typography>
          <Button size="small" disabled={disabled} aria-label={`Remove relation ${label.toLowerCase()} ${name}`}
            onClick={() => onRemove(relation.id, label, name)}>Remove</Button>
        </Stack>
      })}
    </Stack>
  </Box>
}
