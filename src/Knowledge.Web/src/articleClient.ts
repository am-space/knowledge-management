import { jsonWrite, send, type Page } from './httpClient'

export interface ArticleRevision {
  id: string
  version: number
  title: string
  contentMarkdown: string
  createdAt: string
  createdBy: string
}

export type ArticleStatus = 'active' | 'archived'

export interface ArticleStructure {
  id: string
  workspaceId: string
  parentId: string | null
  status: ArticleStatus
  structureVersion: number
}

export interface Article extends ArticleStructure {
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

export interface ArticleRecoveryState extends ArticleStructure {
  effectiveStatus: ArticleStatus
}

export interface ArticleRecoverySummary extends ArticleSummary, ArticleRecoveryState {}

export interface ArticleAncestor {
  id: string
  parentId: string | null
  title: string
}

export interface ArticleContext {
  article: ArticleStructure
  ancestors: ArticleAncestor[]
  hasMoreAncestors: boolean
}

export type ArticleRelationType = 'relates_to' | 'depends_on' | 'supersedes'

export interface ArticleRelation {
  id: string
  workspaceId: string
  sourceId: string
  targetId: string
  type: ArticleRelationType
  direction: 'incoming' | 'outgoing' | 'undirected'
  createdAt: string
  createdBy: string
}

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

export function getArticleContext(workspaceId: string, id: string, signal: AbortSignal) {
  return send<ArticleContext>(`${articlePath(workspaceId, id)}/context`, { signal })
}

export function getArticleRecovery(workspaceId: string, id: string, signal: AbortSignal) {
  return send<ArticleRecoveryState>(`${articlePath(workspaceId, id)}/recovery`, { signal })
}

export function listArticleRecovery(workspaceId: string, parentId: string | null, cursor: string | null, signal: AbortSignal) {
  const query = new URLSearchParams()
  if (parentId !== null) query.set('parentId', parentId)
  if (cursor !== null) query.set('cursor', cursor)
  return send<Page<ArticleRecoverySummary>>(`${articlesPath(workspaceId)}/recovery${query.size ? `?${query}` : ''}`, { signal })
}

export function moveArticle(article: ArticleStructure, parentId: string | null, signal: AbortSignal) {
  return send<ArticleStructure>(`${articlePath(article.workspaceId, article.id)}/parent`,
    jsonWrite('PUT', { parentId, expectedStructureVersion: article.structureVersion }, signal))
}

export function setArticleStatus(article: ArticleStructure, status: ArticleStatus, signal: AbortSignal) {
  return send<ArticleStructure>(`${articlePath(article.workspaceId, article.id)}/status`,
    jsonWrite('PUT', { status, expectedStructureVersion: article.structureVersion }, signal))
}

export function listArticleRelations(workspaceId: string, id: string, cursor: string | null, signal: AbortSignal) {
  const query = new URLSearchParams({ pageSize: '10' })
  if (cursor !== null) query.set('cursor', cursor)
  return send<Page<ArticleRelation>>(`${articlePath(workspaceId, id)}/relations?${query}`, { signal })
}

export function createArticleRelation(article: ArticleStructure, targetId: string, type: ArticleRelationType, signal: AbortSignal) {
  return send<ArticleRelation>(`${articlePath(article.workspaceId, article.id)}/relations`,
    jsonWrite('POST', { targetId, type }, signal))
}

export function removeArticleRelation(workspaceId: string, relationId: string, signal: AbortSignal) {
  return send<void>(`/api/workspaces/${encodeURIComponent(workspaceId)}/relations/${encodeURIComponent(relationId)}`,
    { method: 'DELETE', signal })
}
