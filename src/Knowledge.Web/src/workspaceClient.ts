import { jsonWrite, send, type Page } from './httpClient'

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
