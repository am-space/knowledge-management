import { useCallback, useEffect, useRef, useState } from 'react'
import { normalizeError, type ApiError, type Page } from './httpClient'

interface ListRequest {
  cursor: string | null
  revealId?: string
}

export function usePagedList<T extends { id: string }, P extends Page<T>>(
  fetchPage: (cursor: string | null, signal: AbortSignal) => Promise<P>,
  initialPage?: P,
  revealId?: string,
) {
  const [firstPage, setFirstPage] = useState(initialPage)
  const [items, setItems] = useState<T[]>(initialPage?.items ?? [])
  const [nextCursor, setNextCursor] = useState(initialPage?.nextCursor ?? null)
  const [loading, setLoading] = useState(!initialPage)
  const [settledReveal, setSettledReveal] = useState<string>()
  const [failure, setFailure] = useState<{ error: ApiError; request: ListRequest } | null>(null)
  const activeRequest = useRef<AbortController | null>(null)

  const load = useCallback((request: ListRequest, currentReveal?: string) => {
    activeRequest.current?.abort()
    const controller = new AbortController()
    activeRequest.current = controller
    let cursor = request.cursor

    void fetchPage(cursor, controller.signal).then(async (first) => {
      let page = first
      while (!controller.signal.aborted) {
        if (cursor === null) {
          setFailure(null)
          setFirstPage(page)
          setItems(page.items)
        } else {
          const incoming = page.items
          setItems((current) => {
            const merged = new Map(current.map((item) => [item.id, item]))
            for (const item of incoming) merged.set(item.id, item)
            return [...merged.values()]
          })
        }
        setNextCursor(page.nextCursor)
        if (!request.revealId || page.items.some((item) => item.id === request.revealId) || page.nextCursor === null) return
        cursor = page.nextCursor
        page = await fetchPage(cursor, controller.signal)
      }
    }).catch((error: unknown) => {
      if (!controller.signal.aborted) {
        setFailure({ error: normalizeError(error), request: { ...request, cursor } })
      }
    }).finally(() => {
      if (!controller.signal.aborted) {
        setSettledReveal(currentReveal)
        setLoading(false)
      }
    })
  }, [fetchPage])

  useEffect(() => {
    if (!initialPage || revealId) void load({ cursor: null, revealId }, revealId)
    return () => activeRequest.current?.abort()
  }, [initialPage, load, revealId])

  const loadPage = (request: ListRequest) => {
    setLoading(true)
    setFailure(null)
    void load(request, revealId)
  }

  const revealing = revealId !== settledReveal
  return {
    items, firstPage, loading: loading || revealing, failure: revealing ? undefined : failure?.error, hasMore: nextCursor !== null,
    loadMore: () => loadPage({ cursor: nextCursor }),
    retry: () => {
      if (failure) loadPage({ ...failure.request, cursor: failure.error.errors.cursor ? null : failure.request.cursor })
    },
  }
}
