import { test, expect } from '@playwright/test'

test('local Article survives create, preview, reopen, edit, conflict, and empty-body saves', async ({ page }) => {
  const initialMarkdown = '# Initial heading\n\nExact **Markdown** with trailing spaces.  \n\n- First\n- Second\n'
  const updatedMarkdown = '# Updated heading\n\nA new immutable revision.\n'
  const tree = page.getByRole('navigation', { name: 'Knowledge tree' })
  const title = page.getByRole('textbox', { name: 'Title', exact: true })
  const source = page.getByRole('textbox', { name: 'Markdown source', exact: true })

  await page.goto('/')
  await expect(page.getByText('Local workspace ready', { exact: true })).toBeVisible()
  await page.getByRole('button', { name: 'Create article', exact: true }).click()
  await expect(title).toBeFocused()
  await title.fill('Browser Article')
  await source.fill(initialMarkdown)
  await page.getByRole('tab', { name: 'Preview', exact: true }).click()
  await expect(page.getByRole('heading', { name: 'Initial heading' })).toBeVisible()
  await page.getByRole('tab', { name: 'Markdown source' }).click()
  await expect(source).toHaveValue(initialMarkdown)

  const workspaceId = await page.getByRole('combobox', { name: 'Active workspace' }).inputValue()
  const articlesPath = `/api/workspaces/${workspaceId}/articles`
  const creation = page.waitForResponse(response => response.url().endsWith(articlesPath) && response.request().method() === 'POST')
  await page.getByRole('button', { name: 'Create', exact: true }).click()
  const createdResponse = await creation
  expect(createdResponse.status()).toBe(201)
  const created = await createdResponse.json()
  expect(created.currentRevision.version).toBe(1)
  expect(created.currentRevision.contentMarkdown).toBe(initialMarkdown)
  await expect(page.getByText('Saved revision 1', { exact: true })).toBeVisible()

  // A full reload exercises server discovery and fresh HTTP reads from SQLite.
  await page.reload()
  await tree.getByRole('button', { name: 'Browser Article Revision 1' }).click()
  await expect(source).toHaveValue(initialMarkdown)
  await expect(title).toHaveValue('Browser Article')
  await title.fill('Edited Browser Article')
  await source.fill(updatedMarkdown)
  await page.getByRole('tab', { name: 'Preview', exact: true }).click()
  await expect(page.getByRole('heading', { name: 'Updated heading' })).toBeVisible()
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(page.getByText('Saved revision 2', { exact: true })).toBeVisible()

  await page.reload()
  await tree.getByRole('button', { name: 'Edited Browser Article Revision 2' }).click()
  await expect(source).toHaveValue(updatedMarkdown)
  const persistedResponse = await page.request.get(`${articlesPath}/${created.id}`)
  expect(persistedResponse.status()).toBe(200)
  const persisted = await persistedResponse.json()
  expect(persisted.id).toBe(created.id)
  expect(persisted.currentRevision.version).toBe(2)
  expect(persisted.currentRevision.id).not.toBe(created.currentRevision.id)

  // A second writer makes the browser's revision stale; no HTTP responses are mocked.
  const otherWrite = await page.request.put(`${articlesPath}/${created.id}`, {
    data: { expectedRevisionVersion: 2, title: 'Other writer', contentMarkdown: 'Other content' },
  })
  expect(otherWrite.status()).toBe(200)
  await source.fill('My unsaved draft')
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(page.getByRole('alert')).toContainText('now revision 3')
  await expect(source).toHaveValue('My unsaved draft')
  page.once('dialog', dialog => dialog.dismiss())
  await page.getByRole('button', { name: 'New', exact: true }).click()
  await expect(source).toHaveValue('My unsaved draft')
  page.once('dialog', dialog => dialog.accept())
  await page.getByRole('button', { name: 'Reload server version' }).click()
  await expect(source).toHaveValue('Other content')

  await source.fill('')
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(page.getByText('Saved revision 4', { exact: true })).toBeVisible()
  await page.reload()
  await tree.getByRole('button', { name: 'Other writer Revision 4' }).click()
  await expect(source).toHaveValue('')
  await page.getByRole('tab', { name: 'Preview', exact: true }).click()
  await expect(page.getByText('Nothing to preview yet.')).toBeVisible()
})

test('rediscovers roots and paged children after reload, storage clearing, and a fresh browser context', async ({ browser, baseURL, page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const legacy = await page.request.post('/api/articles', {
    data: { title: 'Existing local Article', contentMarkdown: 'Already stored on the server.' },
  })
  expect(legacy.status()).toBe(201)
  await page.goto('/')
  const workspace = page.getByRole('combobox', { name: 'Active workspace' })
  const tree = page.getByRole('navigation', { name: 'Knowledge tree' })
  const title = page.getByRole('textbox', { name: 'Title', exact: true })
  const source = page.getByRole('textbox', { name: 'Markdown source', exact: true })
  const legacyRow = tree.getByRole('button', { name: 'Existing local Article Revision 1' })
  await expect(legacyRow).toBeVisible()
  const defaultId = await workspace.inputValue()

  await tree.getByRole('button', { name: 'New workspace' }).click()
  await page.getByRole('textbox', { name: 'Workspace name' }).fill('Scratch')
  await page.getByRole('button', { name: 'Create workspace' }).click()
  await workspace.selectOption({ label: 'Scratch' })
  await expect(tree.getByText('No articles yet.')).toBeVisible()
  const newWorkspaceId = await workspace.inputValue()
  expect(newWorkspaceId).not.toBe(defaultId)
  await tree.getByRole('button', { name: 'Rename workspace' }).click()
  await page.getByRole('textbox', { name: 'Workspace name' }).fill('Research notes')
  await page.getByRole('button', { name: 'Save name' }).click()
  await expect(workspace.locator('option:checked')).toHaveText('Research notes')
  await expect(legacyRow).toHaveCount(0)

  const scopedPath = `/api/workspaces/${newWorkspaceId}/articles`
  const rootCreated = page.waitForResponse(response => response.url().endsWith(scopedPath) && response.request().method() === 'POST')
  await page.getByRole('button', { name: 'Create article', exact: true }).click()
  await title.fill('Research index')
  await page.getByRole('button', { name: 'Create', exact: true }).click()
  const rootResponse = await rootCreated
  expect(rootResponse.status()).toBe(201)
  const { id: parentId } = await rootResponse.json()
  await expect(tree.getByRole('button', { name: 'Research index Revision 1' })).toBeVisible()

  for (let index = 1; index <= 50; index += 1) {
    const child = await page.request.post(scopedPath, {
      data: { title: `Reference ${index}`, contentMarkdown: '', parentId },
    })
    expect(child.status()).toBe(201)
  }
  await tree.getByRole('button', { name: 'New child under Research index' }).click()
  await title.fill('Beyond the first page')
  await source.fill('# Nested draft\n\nKeep these spaces.  \n')
  page.once('dialog', dialog => dialog.dismiss())
  await workspace.selectOption(defaultId)
  await expect(workspace).toHaveValue(newWorkspaceId)
  await expect(source).toHaveValue('# Nested draft\n\nKeep these spaces.  \n')
  await page.getByRole('button', { name: 'Create', exact: true }).click()

  const nested = tree.getByRole('button', { name: 'Beyond the first page Revision 1' })
  await expect(nested).toHaveAttribute('aria-current', 'true')
  await expect(legacyRow).toHaveCount(0)
  await tree.getByRole('button', { name: 'Collapse Research index' }).click()
  await expect(nested).toHaveCount(0)
  await expect(source).toHaveValue('# Nested draft\n\nKeep these spaces.  \n')

  await page.reload()
  await expect(workspace).toHaveValue(newWorkspaceId)
  await tree.getByRole('button', { name: 'Expand Research index' }).click()
  await expect(tree.getByRole('button', { name: 'Reference 1 Revision 1' })).toBeVisible()

  const freshPage = await browser.newPage({ baseURL })
  try {
    await freshPage.goto('/')
    const freshWorkspace = freshPage.getByRole('combobox', { name: 'Active workspace' })
    const freshTree = freshPage.getByRole('navigation', { name: 'Knowledge tree' })
    const freshSource = freshPage.getByRole('textbox', { name: 'Markdown source', exact: true })
    await expect(freshWorkspace).toHaveValue(defaultId)
    await freshTree.getByRole('button', { name: 'Existing local Article Revision 1' }).click()
    await expect(freshSource).toHaveValue('Already stored on the server.')
    await expect(freshTree.getByRole('button', { name: 'Research index Revision 1' })).toHaveCount(0)
    await expect(workspace).toHaveValue(newWorkspaceId)
    await freshWorkspace.selectOption({ label: 'Research notes' })
    await freshTree.getByRole('button', { name: 'Expand Research index' }).click()
    await freshTree.getByRole('button', { name: 'Load more child articles' }).click()
    await freshTree.getByRole('button', { name: 'Beyond the first page Revision 1' }).click()
    await expect(freshSource).toHaveValue('# Nested draft\n\nKeep these spaces.  \n')
  } finally {
    await freshPage.close()
  }

  await page.evaluate(() => localStorage.clear())
  await page.reload()
  await expect(legacyRow).toBeVisible()
  await expect(workspace).toHaveValue(defaultId)
  await workspace.selectOption({ label: 'Research notes' })
  await tree.getByRole('button', { name: 'Expand Research index' }).click()
  await expect(nested).toHaveCount(0)
  await tree.getByRole('button', { name: 'Load more child articles' }).click()
  await nested.click()
  await expect(source).toHaveValue('# Nested draft\n\nKeep these spaces.  \n')
})
