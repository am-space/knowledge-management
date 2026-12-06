import { expect, test } from '@playwright/test'

test('finds a nested Article by its Markdown and opens it with the keyboard', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await page.emulateMedia({ colorScheme: 'dark' })

  const directory = await page.request.get('/api/workspaces')
  expect(directory.ok()).toBe(true)
  const { defaultWorkspaceId } = await directory.json()
  const articlesPath = `/api/workspaces/${defaultWorkspaceId}/articles`
  const parentResponse = await page.request.post(articlesPath, { data: { title: 'Findable project', contentMarkdown: '' } })
  expect(parentResponse.status()).toBe(201)
  const parent = await parentResponse.json()
  const markdown = '# Notes\n\nThe **nightfall checklist** is here.\n'
  const nested = await page.request.post(articlesPath, {
    data: { title: 'Deployment steps', contentMarkdown: markdown, parentId: parent.id },
  })
  expect(nested.status()).toBe(201)
  // Title matches fill page one ahead of the nested Markdown match.
  for (let index = 1; index <= 50; index += 1) {
    const match = await page.request.post(articlesPath, {
      data: { title: `Nightfall checklist reference ${index}`, contentMarkdown: '', parentId: parent.id },
    })
    expect(match.status()).toBe(201)
  }
  const otherWorkspace = await page.request.post('/api/workspaces', { data: { name: 'Search elsewhere' } })
  expect(otherWorkspace.status()).toBe(201)
  const { id: otherId } = await otherWorkspace.json()
  const otherMatch = await page.request.post(`/api/workspaces/${otherId}/articles`, {
    data: { title: 'Nightfall checklist in another workspace', contentMarkdown: markdown },
  })
  expect(otherMatch.status()).toBe(201)

  await page.goto('/')
  const tree = page.getByRole('navigation', { name: 'Knowledge tree' })
  const source = page.getByRole('textbox', { name: 'Markdown source' })
  const trigger = tree.getByRole('button', { name: 'Search articles' })
  await tree.getByRole('button', { name: 'Findable project Revision 1' }).click()
  await source.fill('My unsaved draft')
  await trigger.focus()
  await page.keyboard.press('Enter')
  const dialog = page.getByRole('dialog', { name: 'Search articles' })
  const query = dialog.getByRole('textbox', { name: 'Title or Markdown' })
  await expect(query).toBeFocused()
  await page.keyboard.press('Escape')
  await expect(trigger).toBeFocused()
  await page.keyboard.press('Enter')
  await query.fill('nightfall checklist')
  await page.keyboard.press('Enter')

  const results = dialog.getByRole('list', { name: 'Search results' }).getByRole('button')
  await expect(results).toHaveCount(50)
  await page.keyboard.press('ArrowDown')
  await expect(results.first()).toBeFocused()
  await results.last().focus()
  await page.keyboard.press('Tab')
  await expect(dialog.getByRole('button', { name: 'Load more results' })).toBeFocused()
  await page.keyboard.press('Enter')

  const hit = dialog.getByRole('button', { name: 'Deployment steps, revision 1' })
  await expect(results).toHaveCount(51)
  await expect(hit).toHaveAccessibleDescription(/\*\*nightfall checklist\*\*/)
  await expect(hit).toBeFocused()
  page.once('dialog', confirmation => confirmation.dismiss())
  await page.keyboard.press('Enter')
  await expect(hit).toBeFocused()
  await page.setViewportSize({ width: 1280, height: 800 })
  await page.emulateMedia({ colorScheme: 'light' })
  await expect(hit).toBeInViewport()
  page.once('dialog', confirmation => confirmation.accept())
  await page.keyboard.press('Enter')

  await expect(dialog).toHaveCount(0)
  await expect(page.getByRole('textbox', { name: 'Title' })).toBeFocused()
  await expect(source).toHaveValue(markdown)
  await tree.getByRole('button', { name: 'Expand Findable project' }).click()
  await expect(tree.getByRole('button', { name: 'Deployment steps Revision 1' })).toHaveAttribute('aria-current', 'true')
})
