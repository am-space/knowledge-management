import { ApiError, jsonWrite, send, sendResponse, type Page } from './httpClient'

export interface Workspace {
  id: string
  name: string
  createdAt: string
  createdBy: string
}

export interface WorkspacePage extends Page<Workspace> {
  defaultWorkspaceId: string
}

const path = '/api/workspaces'

export function listWorkspaces(cursor: string | null, signal: AbortSignal) {
  const query = cursor === null ? '' : `?${new URLSearchParams({ cursor })}`
  return send<WorkspacePage>(path + query, { signal })
}

export function getWorkspace(id: string, signal: AbortSignal) {
  return send<Workspace>(`${path}/${encodeURIComponent(id)}`, { signal })
}

export function createWorkspace(name: string, signal: AbortSignal) {
  return send<Workspace>(path, jsonWrite('POST', { name }, signal))
}

export function renameWorkspace(id: string, name: string, signal: AbortSignal) {
  return send<Workspace>(`${path}/${encodeURIComponent(id)}`, jsonWrite('PUT', { name }, signal))
}

export function getWorkspaceExport(id: string, signal: AbortSignal) {
  return sendResponse(`${path}/${encodeURIComponent(id)}/export`, { signal }, async (response) => {
    const disposition = response.headers.get('Content-Disposition') ?? ''
    const filename = /^attachment;\s*filename="([^"]+)"$/i.exec(disposition)?.[1]
    const contentType = response.headers.get('Content-Type')?.split(';', 1)[0].trim().toLowerCase()
    if (response.status !== 200 || filename !== `workspace-${id}.json` || contentType !== 'application/json') {
      throw new ApiError('server', 'The server did not return a workspace export file.')
    }

    const blob = await response.blob()
    if (blob.size === 0) throw new ApiError('server', 'The server returned an empty workspace export file.')
    // A completed HTTP body can still contain truncated JSON. Keep the original bytes for download.
    JSON.parse(await blob.text())
    return { blob, filename }
  })
}
