import { readFile } from 'node:fs/promises'
import { expect, test } from '@playwright/test'

test('downloads the selected workspace and preserves exact saved history and relations', async ({ page }) => {
  const workspaceResponse = await page.request.post('/api/workspaces', { data: { name: 'Release notes export' } })
  expect(workspaceResponse.status()).toBe(201)
  const workspace = await workspaceResponse.json()
  const path = `/api/workspaces/${workspace.id}/articles`
  const create = async (title, contentMarkdown, parentId = null) => {
    const response = await page.request.post(path, { data: { title, contentMarkdown, parentId } })
    expect(response.status()).toBe(201)
    return response.json()
  }
  const project = await create('Export project', '# Release notes\n')
  const originalMarkdown = '# Draft 雪\r\n\r\nVerify recovery.  \r\n'
  const requirement = await create('Recovery requirement', originalMarkdown, project.id)
  const savedMarkdown = '# Approved\r\n\r\nRecovery checked.  \r\n'
  const update = await page.request.put(`${path}/${requirement.id}`, {
    data: { title: 'Recovery requirement', contentMarkdown: savedMarkdown, expectedRevisionVersion: 1 },
  })
  expect(update.status()).toBe(200)
  const { currentRevision } = await update.json()
  const link = await page.request.post(`${path}/${requirement.id}/relations`, {
    data: { targetId: project.id, type: 'depends_on' },
  })
  expect(link.status()).toBe(201)
  const relation = await link.json()

  await page.goto('/')
  const picker = page.getByRole('combobox', { name: 'Active workspace' })
  await picker.selectOption(workspace.id)
  await expect(picker).toHaveValue(workspace.id)
  const tree = page.getByRole('navigation', { name: 'Knowledge tree' })
  await tree.getByRole('button', { name: 'Expand Export project' }).click()
  await tree.getByRole('button', { name: 'Recovery requirement Revision 2' }).click()
  const source = page.getByRole('textbox', { name: 'Markdown source', exact: true })
  await source.fill('An unsaved draft stays in the editor.')

  const downloaded = page.waitForEvent('download')
  await tree.getByRole('button', { name: 'Download workspace export' }).press('Enter')
  const file = await downloaded
  expect(file.suggestedFilename()).toBe(`workspace-${workspace.id}.json`)
  const exported = JSON.parse(await readFile(await file.path(), 'utf8'))
  expect(exported.formatVersion).toBe(1)
  expect(exported.workspace).toMatchObject({ id: workspace.id, name: workspace.name })
  expect(exported.articles).toHaveLength(2)
  expect(exported.articles).toContainEqual(expect.objectContaining({
    id: requirement.id, parentId: project.id, currentRevisionId: currentRevision.id,
  }))
  expect(exported.revisions.filter(revision => revision.nodeId === requirement.id)).toEqual([
    { ...requirement.currentRevision, nodeId: requirement.id },
    { ...currentRevision, nodeId: requirement.id },
  ])
  expect(exported.relations).toEqual([expect.objectContaining({
    id: relation.id, sourceId: requirement.id, targetId: project.id, type: 'depends_on',
  })])
  await expect(source).toHaveValue('An unsaved draft stays in the editor.')
})
