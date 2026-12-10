import { Alert, Button, Stack, TextField, Typography } from '@mui/material'
import { useEffect, useRef, useState } from 'react'
import { errorMessage, normalizeError, type ApiError } from './httpClient'
import WorkspaceExportButton from './WorkspaceExportButton'
import { createWorkspace, renameWorkspace, type Workspace } from './workspaceClient'

interface Props {
  activeId?: string
  workspaces: Workspace[]
  locked: boolean
  loading: boolean
  hasMore: boolean
  failure?: ApiError
  onSelect: (id: string) => void
  onSaved: (workspace: Workspace) => void
  onLoadMore: () => void
  onRetry: () => void
}

export default function WorkspacePanel(props: Props) {
  const active = props.workspaces.find((workspace) => workspace.id === props.activeId)
  const names = new Map<string, number>()
  for (const { name } of props.workspaces) names.set(name, (names.get(name) ?? 0) + 1)
  const [form, setForm] = useState<{ workspace?: Workspace; name: string } | null>(null)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState<ApiError | null>(null)
  const [status, setStatus] = useState('')
  const pendingWrite = useRef<AbortController | null>(null)
  const nameInput = useRef<HTMLInputElement>(null)
  const createButton = useRef<HTMLButtonElement>(null)
  const renameButton = useRef<HTMLButtonElement>(null)

  useEffect(() => () => pendingWrite.current?.abort(), [])
  const editing = form !== null
  useEffect(() => {
    if (editing) nameInput.current?.focus()
  }, [editing])

  const begin = (workspace?: Workspace) => {
    if (form) return
    setError(null)
    setStatus('')
    setForm({ workspace, name: workspace?.name ?? '' })
  }

  const close = (workspace?: Workspace) => {
    setForm(null)
    setError(null)
    if (workspace) renameButton.current?.focus()
    else createButton.current?.focus()
  }

  const save = async () => {
    if (!form || pendingWrite.current) return
    const controller = new AbortController()
    pendingWrite.current = controller
    setSaving(true)
    setStatus('')
    setError(null)
    try {
      const result = form.workspace
        ? await renameWorkspace(form.workspace.id, form.name, controller.signal)
        : await createWorkspace(form.name, controller.signal)
      if (controller.signal.aborted) return
      props.onSaved(result)
      setStatus(form.workspace ? 'Workspace renamed.' : 'Workspace created. Select it to open it.')
      close(form.workspace)
    } catch (requestError) {
      if (!controller.signal.aborted) setError(normalizeError(requestError))
    } finally {
      if (!controller.signal.aborted) {
        pendingWrite.current = null
        setSaving(false)
      }
    }
  }

  return <Stack component="section" aria-label="Workspaces" spacing={1}>
    <TextField select label="Active workspace" id="workspace-selection" value={active?.id ?? ''} fullWidth size="small"
      disabled={props.locked || props.workspaces.length === 0 || editing}
      onChange={(event) => props.onSelect(event.target.value)} slotProps={{ select: { native: true }, inputLabel: { shrink: true } }}>
      {!active && <option value="" disabled>Choose a workspace</option>}
      {props.workspaces.map((workspace) => <option key={workspace.id} value={workspace.id}>
        {(names.get(workspace.name) ?? 0) > 1
          ? `${workspace.name} (${workspace.id})` : workspace.name}
      </option>)}
    </TextField>
    {props.loading && <Typography role="status" variant="body2">Loading workspaces…</Typography>}
    {props.failure && <Alert severity="error"
      action={<Button color="inherit" onClick={props.onRetry}>{props.failure.errors.cursor ? 'Refresh workspaces' : 'Retry workspaces'}</Button>}>
      {errorMessage(props.failure)}
    </Alert>}
    {!props.loading && !props.failure && props.workspaces.length === 0 && <Typography variant="body2">No workspaces available.</Typography>}
    {!props.loading && !props.failure && props.hasMore && <Button onClick={props.onLoadMore}>Load more workspaces</Button>}
    <Stack direction="row" flexWrap="wrap" gap={1}>
      <Button ref={createButton} onClick={() => begin()} aria-expanded={editing && !form.workspace} aria-disabled={editing}>New workspace</Button>
      <Button ref={renameButton} onClick={() => begin(active)} aria-expanded={editing && Boolean(form.workspace)} aria-disabled={editing} disabled={!active}>Rename workspace</Button>
      {active && <WorkspaceExportButton key={active.id} workspaceId={active.id} />}
    </Stack>
    {form && <Stack spacing={1} component="form" aria-label={form.workspace ? `Rename ${form.workspace.name}` : 'New workspace'}
      onSubmit={(event) => { event.preventDefault(); void save() }}>
      {error && <Alert id="workspace-save-error" severity="error">{errorMessage(error)}</Alert>}
      <TextField label="Workspace name" size="small" inputRef={nameInput} value={form.name} required
        disabled={saving} error={Boolean(error?.errors.name)} slotProps={{ htmlInput: {
          'aria-describedby': error?.errors.name ? 'workspace-save-error' : undefined,
        } }}
        onChange={(event) => setForm({ ...form, name: event.target.value })} />
      <Stack direction="row" spacing={1}>
        <Button type="submit" variant="contained" disabled={saving}>{saving ? 'Saving workspace…' : form.workspace ? 'Save name' : 'Create workspace'}</Button>
        <Button disabled={saving} onClick={() => close(form.workspace)}>Cancel</Button>
      </Stack>
    </Stack>}
    {status && <Typography role="status" variant="body2">{status}</Typography>}
  </Stack>
}
