import { Box, Button, Dialog, DialogContent, DialogTitle, Stack, Typography, useMediaQuery, useTheme } from '@mui/material'
import { useId, useState, type ReactNode } from 'react'
import ArticleSearchDialog from './ArticleSearchDialog'

export function ArticleManagementDialog({ title, writing, onClose, children }: {
  title: string
  writing: boolean
  onClose: () => void
  children: ReactNode
}) {
  const titleId = useId()
  const theme = useTheme()
  const fullScreen = useMediaQuery(theme.breakpoints.down('sm'))
  return <Dialog open fullWidth fullScreen={fullScreen} maxWidth="md" aria-labelledby={titleId}
    disableRestoreFocus onClose={() => { if (!writing) onClose() }}>
    <Stack direction="row" justifyContent="space-between" alignItems="center" sx={{ pr: 2 }}>
      <DialogTitle id={titleId}>{title}</DialogTitle>
      <Button autoFocus disabled={writing} onClick={onClose}>Close</Button>
    </Stack>
    <DialogContent dividers>{children}</DialogContent>
  </Dialog>
}

export interface ArticleTarget {
  id: string
  title: string
}

export function ArticleTargetPicker({ workspaceId, excludeId, label, target, disabled, onSelect }: {
  workspaceId: string
  excludeId: string
  label: string
  target: ArticleTarget | null
  disabled: boolean
  onSelect: (target: ArticleTarget) => void
}) {
  const [open, setOpen] = useState(false)
  return <Box sx={{ minWidth: 0 }}>
    <Button aria-haspopup="dialog" disabled={disabled} onClick={() => setOpen(true)}>{label}</Button>
    {target && <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{target.title}</Typography>}
    {open && <ArticleSearchDialog title={label} workspaceId={workspaceId} excludeId={excludeId} restoreFocus openingArticle={false}
      onOpen={(hit) => { onSelect({ id: hit.id, title: hit.title }); setOpen(false) }} onClose={() => setOpen(false)} />}
  </Box>
}
