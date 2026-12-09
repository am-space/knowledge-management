import { expect, test } from '@playwright/test'

test('compares exact revision Markdown and restores after a concurrent edit without losing a draft', async ({ context, page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await page.emulateMedia({ colorScheme: 'dark' })
  await context.grantPermissions(['clipboard-read', 'clipboard-write'])

  const originalMarkdown = '# Large revision\n\n'
    + '\tindented code with <tag> and Unicode 雪  \n\n'
    + Array.from({ length: 1_200 }, (_, index) =>
      `## Section ${index + 1}\n\nA **repeatable** note with [reference](/notes), punctuation, and a hard break.  \nNext line.\n\n`).join('')
    + '```md\n# Literal heading\n```\n'
  const secondMarkdown = '# Short revision\n\nDifferent exact text.  \n'
  const title = page.getByRole('textbox', { name: 'Title', exact: true })
  const source = page.getByRole('textbox', { name: 'Markdown source' })
  const launcher = page.getByRole('button', { name: 'Revision history' })
  const dialog = page.getByRole('dialog', { name: 'Revision history' })
  const inspect = dialog.getByRole('combobox', { name: 'Revision to inspect' })
  const compare = dialog.getByRole('combobox', { name: 'Compare with' })
  const restore = dialog.getByRole('button', { name: 'Restore revision 1' })

  await page.goto('/')
  await page.getByRole('button', { name: 'Create article', exact: true }).click()
  await title.fill('Large history Article')
  await page.evaluate(markdown => navigator.clipboard.writeText(markdown), originalMarkdown)
  await source.focus()
  await page.keyboard.press('ControlOrMeta+V')
  await expect(source).toHaveValue(originalMarkdown)
  await page.getByRole('tab', { name: 'Preview' }).click()
  await expect(page.getByRole('heading', { name: 'Section 1200' })).toBeVisible()
  await page.getByRole('tab', { name: 'Markdown source' }).click()
  await expect(source).toHaveValue(originalMarkdown)

  const workspaceId = await page.getByRole('combobox', { name: 'Active workspace' }).inputValue()
  const articlesPath = `/api/workspaces/${workspaceId}/articles`
  const creation = page.waitForResponse(response => response.url().endsWith(articlesPath) && response.request().method() === 'POST')
  await page.getByRole('button', { name: 'Create', exact: true }).click()
  const createdResponse = await creation
  expect(createdResponse.status()).toBe(201)
  const { id, currentRevision: original } = await createdResponse.json()
  expect(original.contentMarkdown).toBe(originalMarkdown)
  const articlePath = `${articlesPath}/${id}`

  await title.fill('Short history Article')
  await source.fill(secondMarkdown)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(page.getByText('Saved revision 2', { exact: true })).toBeVisible()
  await title.fill('Draft title')
  await source.fill('My unsaved draft  \n')

  let releaseHistory
  const historyDelay = new Promise(resolve => { releaseHistory = resolve })
  const isHistory = url => url.pathname === `${articlePath}/revisions`
  await page.route(isHistory, async route => {
    await historyDelay
    await route.fulfill({ status: 503, json: { title: 'History temporarily unavailable.' } })
  })
  await launcher.focus()
  await page.keyboard.press('Enter')
  await expect(dialog.getByRole('button', { name: 'Close' })).toBeFocused()
  await expect(dialog.getByText('Loading revision history…')).toBeVisible()
  releaseHistory()
  await expect(dialog.getByRole('alert')).toHaveText('History temporarily unavailable.')
  await page.unroute(isHistory)
  await page.keyboard.press('Tab')
  await expect(dialog.getByRole('button', { name: 'Retry history' })).toBeFocused()
  await page.keyboard.press('Enter')
  await expect(inspect).toBeFocused()
  // Native select typeahead works with Chromium's platform-specific key handling.
  await page.keyboard.type('Revision 1')
  await expect(inspect).toHaveValue(original.id)
  await page.keyboard.press('Tab')
  await expect(compare).toBeFocused()
  await page.keyboard.type('Revision 2')
  await expect(dialog.getByText('Titles differ. Markdown differs.')).toBeVisible()
  const olderSource = dialog.getByRole('region', { name: 'Markdown for revision 1' })
  const newerSource = dialog.getByRole('region', { name: 'Markdown for revision 2' })
  expect(await olderSource.textContent()).toBe(originalMarkdown)
  expect(await newerSource.textContent()).toBe(secondMarkdown)
  await page.keyboard.press('Tab')
  await expect(olderSource).toBeFocused()
  await page.keyboard.press('Escape')
  await expect(launcher).toBeFocused()
  await expect(source).toHaveValue('My unsaved draft  \n')

  await page.setViewportSize({ width: 1280, height: 800 })
  await page.emulateMedia({ colorScheme: 'light' })
  await page.keyboard.press('Enter')
  await inspect.selectOption({ label: 'Revision 1' })
  const otherWrite = await page.request.put(articlePath, {
    data: { expectedRevisionVersion: 2, title: 'Concurrent title', contentMarkdown: 'Concurrent edit' },
  })
  expect(otherWrite.status()).toBe(200)
  page.once('dialog', confirmation => confirmation.accept())
  await restore.press('Enter')
  await expect(dialog.getByRole('alert')).toContainText('The server is now at revision 3. Your draft is preserved.')
  await expect(restore).toBeDisabled()
  await dialog.getByRole('button', { name: 'Refresh history' }).click()
  await expect(inspect.locator('option:checked')).toHaveText('Revision 3')
  await inspect.selectOption({ label: 'Revision 1' })
  page.once('dialog', confirmation => confirmation.accept())
  await restore.press('Enter')
  await expect(page.getByText('Restored revision 1 as revision 4. Your unsaved draft is preserved.')).toBeVisible()
  await expect(launcher).toBeFocused()
  await expect(title).toHaveValue('Draft title')
  await expect(source).toHaveValue('My unsaved draft  \n')

  const read = await page.request.get(`${articlePath}/revisions`)
  expect(read.status()).toBe(200)
  const { items } = await read.json()
  expect(items.map(revision => revision.version)).toEqual([4, 3, 2, 1])
  expect(items[0]).toMatchObject({ title: original.title, contentMarkdown: originalMarkdown })
  expect(items[0].id).not.toBe(original.id)
  expect(items[3]).toEqual(original)
  const tree = page.getByRole('navigation', { name: 'Knowledge tree' })
  page.once('dialog', confirmation => confirmation.accept())
  await tree.getByRole('button', { name: 'Large history Article Revision 4' }).click()
  await expect(source).toHaveValue(originalMarkdown)
})
