const key = 'knowledge.activeWorkspaceId'
const canonicalId = /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/

export function readWorkspacePreference() {
  let id: string | null = null
  try { id = localStorage.getItem(key) } catch { /* Storage is optional. */ }
  return { id: id && canonicalId.test(id) ? id : null, invalid: id !== null && !canonicalId.test(id) }
}

export function rememberWorkspace(id: string) {
  try { localStorage.setItem(key, id) } catch { /* Storage is optional. */ }
}
