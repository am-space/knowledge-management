import type { ArticleStatus, ArticleStructure } from './articleClient'
import { errorMessage, type ApiError } from './httpClient'

export type RunArticleWrite = <T>(operation: (signal: AbortSignal) => Promise<T>) => Promise<T>
export type StructureChange = { parentId: string | null } | { status: ArticleStatus }
export type ChangeArticleStructure = (article: ArticleStructure, change: StructureChange) => Promise<void>

export function articleManagementError(error: ApiError, missingArticle = 'Article not found or unavailable.') {
  switch (error.problemType) {
    case 'urn:knowledge:problem:structure-conflict':
      return error.currentStructureVersion
        ? `The server is now at structure version ${error.currentStructureVersion}. Refresh before retrying.`
        : 'The article structure changed on the server. Refresh before retrying.'
    case 'urn:knowledge:problem:hierarchy-conflict':
      return 'An article cannot be moved under one of its descendants.'
    case 'urn:knowledge:problem:article-archived':
      return 'An article involved is archived. Restore any blocking ancestors first in Article recovery.'
    case 'urn:knowledge:problem:relation-conflict':
      if (error.reason === 'duplicate') return 'This relation already exists.'
      if (error.reason === 'cycle') return 'This relation would create a cycle.'
      return 'This relation conflicts with existing relations.'
    case 'urn:knowledge:problem:article-not-found':
      return missingArticle
    case 'urn:knowledge:problem:relation-not-found':
      return 'This relation is unavailable. Refresh the relation list.'
    default:
      return errorMessage(error)
  }
}
