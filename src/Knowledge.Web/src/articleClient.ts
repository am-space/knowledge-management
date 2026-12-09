import { jsonWrite, send, type Page } from './httpClient'

export interface ArticleRevision {
  id: string
  version: number
  title: string
  contentMarkdown: string
  createdAt: string
  createdBy: string
}

export interface Article {
  id: string
  workspaceId: string
  parentId: string | null
  type: 'article'
  createdAt: string
  createdBy: string
  currentRevision: ArticleRevision
}

export interface ArticleSummary {
  id: string
  workspaceId: string
  parentId: string | null
  type: 'article'
  title: string
  createdAt: string
  currentRevisionId: string
  currentRevisionVersion: number
  hasChildren: boolean
}

export type ArticlePage = Page<ArticleSummary>
export type ArticleRevisionPage = Page<ArticleRevision>

export interface ArticleSearchHit {
  id: string
  workspaceId: string
  title: string
  revisionId: string
  revisionVersion: number
  excerpt: string
}

export type ArticleSearchPage = Page<ArticleSearchHit>

function articlesPath(workspaceId: string) {
  return `/api/workspaces/${encodeURIComponent(workspaceId)}/articles`
}

function articlePath(workspaceId: string, id: string) {
  return `${articlesPath(workspaceId)}/${encodeURIComponent(id)}`
}

export function listArticles(workspaceId: string, parentId: string | null, cursor: string | null, signal: AbortSignal) {
  const query = new URLSearchParams()
  if (parentId !== null) query.set('parentId', parentId)
  if (cursor !== null) query.set('cursor', cursor)
  return send<ArticlePage>(articlesPath(workspaceId) + (query.size ? `?${query}` : ''), { signal })
}

export function searchArticles(workspaceId: string, q: string, cursor: string | null, signal: AbortSignal) {
  const query = new URLSearchParams({ q })
  if (cursor !== null) query.set('cursor', cursor)
  return send<ArticleSearchPage>(`${articlesPath(workspaceId)}/search?${query}`, { signal })
}

export function createArticle(workspaceId: string, parentId: string | null, title: string, contentMarkdown: string, signal: AbortSignal) {
  return send<Article>(articlesPath(workspaceId), jsonWrite('POST', { title, contentMarkdown, parentId }, signal))
}

export function getArticle(workspaceId: string, id: string, signal: AbortSignal) {
  return send<Article>(articlePath(workspaceId, id), { signal })
}

export function updateArticle(workspaceId: string, article: Article, title: string, contentMarkdown: string, signal: AbortSignal) {
  return send<Article>(articlePath(workspaceId, article.id),
    jsonWrite('PUT', { expectedRevisionVersion: article.currentRevision.version, title, contentMarkdown }, signal))
}

export function listArticleRevisions(article: Article, cursor: string | null, signal: AbortSignal) {
  const query = new URLSearchParams({ pageSize: '10' })
  if (cursor !== null) query.set('cursor', cursor)
  return send<ArticleRevisionPage>(`${articlePath(article.workspaceId, article.id)}/revisions?${query}`, { signal })
}

export function restoreArticleRevision(article: Article, revisionId: string, expectedRevisionVersion: number, signal: AbortSignal) {
  return send<Article>(`${articlePath(article.workspaceId, article.id)}/revisions/${encodeURIComponent(revisionId)}/restore`,
    jsonWrite('POST', { expectedRevisionVersion }, signal))
}
