interface ProblemDetails {
  type?: string
  title?: string
  detail?: string
  articleId?: string
  errors?: Record<string, string[]>
  currentRevisionVersion?: number
  currentStructureVersion?: number
  reason?: string
}

export class ApiError extends Error {
  constructor(
    readonly kind: 'validation' | 'not-found' | 'conflict' | 'forbidden' | 'server' | 'unreachable',
    message: string,
    readonly errors: Record<string, string[]> = {},
    readonly currentRevisionVersion?: number,
    readonly problemType?: string,
    readonly currentStructureVersion?: number,
    readonly reason?: string,
    readonly problem?: Pick<ProblemDetails, 'detail' | 'articleId'>,
  ) {
    super(message)
  }
}

export interface Page<T> {
  items: T[]
  nextCursor: string | null
}

export function send<T>(url: string, init?: RequestInit): Promise<T> {
  const timeout = init?.method ? undefined : AbortSignal.timeout(15_000)
  return sendResponse<T>(url, init, async (response) =>
    (response.status === 204 ? undefined : await response.json()) as T, timeout)
}

export async function sendResponse<T>(
  url: string,
  init: RequestInit | undefined,
  read: (response: Response) => Promise<T>,
  timeout?: AbortSignal,
): Promise<T> {
  const signal = init?.signal && timeout ? AbortSignal.any([init.signal, timeout]) : init?.signal ?? timeout
  let response: Response
  try {
    response = await fetch(url, { ...init, signal, headers: { Accept: 'application/json', ...init?.headers } })
    if (response.ok) return await read(response)
  } catch (error) {
    if (init?.signal?.aborted || error instanceof ApiError) throw error
    if (timeout?.aborted) throw new ApiError('unreachable', 'The request timed out. Please try again.')
    if (error instanceof SyntaxError) throw new ApiError('server', 'The server returned an unreadable response.')
    throw new ApiError('unreachable', 'The server could not be reached. Check that it is running and try again.')
  }

  let problem: ProblemDetails | null = null
  try { problem = (await response.json()) as ProblemDetails } catch { /* Use the status fallback. */ }
  const kind = response.status === 400 ? 'validation' : response.status === 404 ? 'not-found'
    : response.status === 409 ? 'conflict' : response.status === 403 ? 'forbidden' : 'server'
  throw new ApiError(kind, problem?.title ?? `The request failed (${response.status}).`,
    problem?.errors, problem?.currentRevisionVersion, problem?.type, problem?.currentStructureVersion, problem?.reason, {
      detail: typeof problem?.detail === 'string' ? problem.detail : undefined,
      articleId: typeof problem?.articleId === 'string' ? problem.articleId : undefined,
    })
}

export function jsonWrite(method: 'POST' | 'PUT', body: object, signal?: AbortSignal): RequestInit {
  return { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body), signal }
}

export function normalizeError(error: unknown): ApiError {
  return error instanceof ApiError ? error : new ApiError('server', 'Something went wrong. Please try again.')
}

export function errorMessage(error: ApiError): string {
  if (error.kind === 'conflict') {
    const version = error.currentRevisionVersion ? ` (now revision ${error.currentRevisionVersion})` : ''
    return `This article changed on the server${version}. Your draft is preserved. Reload the server version when you are ready.`
  }
  if (error.kind === 'forbidden') return 'Workspace access denied.'
  if (error.kind === 'not-found') {
    return error.problemType === 'urn:knowledge:problem:workspace-not-found'
      ? 'Workspace not found or unavailable.'
      : 'Article not found.'
  }
  if (error.kind === 'validation') {
    return Object.values(error.errors).flat().join(' ') || error.message
  }
  return error.message
}
