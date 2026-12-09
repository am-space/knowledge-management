import AddOutlined from '@mui/icons-material/AddOutlined'
import ArticleOutlined from '@mui/icons-material/ArticleOutlined'
import ExpandLess from '@mui/icons-material/ExpandLess'
import ExpandMore from '@mui/icons-material/ExpandMore'
import { Alert, Box, Button, IconButton, List, ListItemButton, ListItemIcon, ListItemText, Stack, Typography } from '@mui/material'
import { useCallback, useState } from 'react'
import { listArticles, type ArticlePage, type ArticleRevision, type ArticleSummary } from './articleClient'
import { errorMessage } from './httpClient'
import { usePagedList } from './usePagedList'

export interface ArticleParent {
  id: string
  title: string
  path: string[]
}

export interface RevealTarget {
  id: string
  createdId: string
}

interface TreeProps {
  workspaceId: string
  roots: ArticlePage
  refreshVersion: number
  selectedId?: string
  openingId?: string
  locked: boolean
  knownArticles: ReadonlyMap<string, Pick<ArticleRevision, 'title' | 'version'>>
  createdChildren: ReadonlyMap<string | null, RevealTarget>
  onOpen: (id: string) => void
  onCreate: (parent: ArticleParent | null) => void
}

export default function ArticleTree(props: TreeProps) {
  const [expansion, setExpansion] = useState(new Map<string, { expanded: boolean; childId?: string }>())
  const isExpanded = (id: string) => {
    const childId = props.createdChildren.get(id)?.createdId
    const entry = expansion.get(id)
    return entry?.childId === childId ? entry?.expanded ?? false : Boolean(childId)
  }

  return <ArticleBranch key={props.refreshVersion} {...props} parentId={null} path={[]} isExpanded={isExpanded} onToggle={(id) => {
    const expanded = !isExpanded(id)
    setExpansion((current) => new Map(current).set(id, { expanded, childId: props.createdChildren.get(id)?.createdId }))
  }} />
}

interface BranchProps extends TreeProps {
  parentId: string | null
  path: string[]
  isExpanded: (id: string) => boolean
  onToggle: (id: string) => void
}

function ArticleBranch(props: BranchProps) {
  const { workspaceId, parentId, path, roots, openingId, selectedId, locked, createdChildren, knownArticles, isExpanded, onToggle, onCreate, onOpen } = props
  const fetchPage = useCallback((cursor: string | null, signal: AbortSignal) =>
    listArticles(workspaceId, parentId, cursor, signal), [workspaceId, parentId])
  const initialPage = parentId === null && props.refreshVersion === 0 ? roots : undefined
  const page = usePagedList<ArticleSummary, ArticlePage>(fetchPage, initialPage, createdChildren.get(parentId)?.id)

  return <>
    <List component="ul" disablePadding aria-label={parentId === null ? 'Root articles' : 'Child articles'}>
      {page.items.map((item) => {
        const revision = knownArticles.get(item.id)
        const title = revision && revision.version >= item.currentRevisionVersion ? revision.title : item.title
        const version = Math.max(revision?.version ?? 0, item.currentRevisionVersion)
        const hasChildren = item.hasChildren || createdChildren.has(item.id)
        const expanded = hasChildren && isExpanded(item.id)
        const itemPath = [...path, item.id]
        return <Box component="li" key={item.id} sx={{ listStyle: 'none' }}>
          <Stack direction="row" alignItems="center">
            {hasChildren ? <IconButton size="small" aria-expanded={expanded}
              aria-label={`${expanded ? 'Collapse' : 'Expand'} ${title}`} onClick={() => onToggle(item.id)}>
              {expanded ? <ExpandLess /> : <ExpandMore />}
            </IconButton> : <Box sx={{ width: 30, flexShrink: 0 }} />}
            <ListItemButton component="button" type="button" selected={selectedId === item.id}
              aria-current={selectedId === item.id ? 'true' : undefined}
              aria-busy={openingId === item.id || undefined} disabled={locked} onClick={() => onOpen(item.id)} sx={{ minWidth: 0, flex: 1 }}>
              <ListItemIcon sx={{ minWidth: 30 }}><ArticleOutlined fontSize="small" /></ListItemIcon>
              <ListItemText primary={title} secondary={`Revision ${version}`} sx={{ overflowWrap: 'anywhere' }} />
            </ListItemButton>
            <IconButton size="small" aria-label={`New child under ${title}`} disabled={locked}
              onClick={() => onCreate({ id: item.id, title, path: itemPath })}><AddOutlined fontSize="small" /></IconButton>
          </Stack>
          {expanded && <Box sx={{ ml: 1, pl: 0.5, borderLeft: 1, borderColor: 'divider' }}>
            <ArticleBranch {...props} parentId={item.id} path={itemPath} />
          </Box>}
        </Box>
      })}
    </List>
    {page.loading && <Typography role="status" variant="body2">{parentId === null ? 'Loading articles…' : 'Loading child articles…'}</Typography>}
    {!page.loading && !page.failure && page.items.length === 0 && <Typography color="text.secondary">
      {parentId === null ? 'No articles yet.' : 'No child articles.'}
    </Typography>}
    {page.failure && <Alert severity="error"
      action={<Button color="inherit" onClick={page.retry}>{page.failure.errors.cursor ? 'Refresh articles' : 'Retry articles'}</Button>}>
      {errorMessage(page.failure)}
    </Alert>}
    {!page.loading && !page.failure && page.hasMore && <Button onClick={page.loadMore}>
      {parentId === null ? 'Load more articles' : 'Load more child articles'}
    </Button>}
  </>
}
