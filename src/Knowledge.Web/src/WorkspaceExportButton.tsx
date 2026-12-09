import { Alert, Button, Typography } from '@mui/material'
import { useLayoutEffect, useRef, useState } from 'react'
import { normalizeError, type ApiError } from './httpClient'
import { getWorkspaceExport } from './workspaceClient'

export default function WorkspaceExportButton({ workspaceId }: { workspaceId: string }) {
  const pending = useRef<AbortController | null>(null)
  const [exporting, setExporting] = useState(false)
  const [error, setError] = useState<ApiError | null>(null)

  useLayoutEffect(() => () => pending.current?.abort(), [])

  const download = async () => {
    if (pending.current) return
    const controller = new AbortController()
    pending.current = controller
    setExporting(true)
    setError(null)
    try {
      const { blob, filename } = await getWorkspaceExport(workspaceId, controller.signal)
      if (controller.signal.aborted) return
      const url = URL.createObjectURL(blob)
      const link = document.createElement('a')
      link.href = url
      link.download = filename
      link.hidden = true
      document.body.append(link)
      try {
        link.click()
      } finally {
        link.remove()
        window.setTimeout(() => URL.revokeObjectURL(url), 0)
      }
    } catch (requestError) {
      if (!controller.signal.aborted) setError(normalizeError(requestError))
    } finally {
      if (!controller.signal.aborted) {
        pending.current = null
        setExporting(false)
      }
    }
  }

  const articleId = error?.problemType === 'urn:knowledge:problem:workspace-export-incomplete'
    ? error.problem?.articleId : undefined

  return <>
    <Button loading={exporting} onClick={() => void download()}>
      {exporting ? 'Preparing workspace export…' : 'Download workspace export'}
    </Button>
    {error && <Alert severity="error" sx={{ width: '100%', overflowWrap: 'anywhere' }}>
      {error.message}
      {error.problem?.detail && <Typography variant="body2">{error.problem.detail}</Typography>}
      {articleId && <Typography variant="body2">Affected Article {articleId}</Typography>}
    </Alert>}
  </>
}
