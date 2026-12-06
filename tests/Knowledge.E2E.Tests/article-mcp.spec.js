import { test, expect } from '@playwright/test'

test('discovers and edits an Article created by a local MCP client', async ({ page, request }) => {
  const endpoint = 'http://127.0.0.1:5081/mcp'
  const headers = { Accept: 'application/json, text/event-stream' }
  let nextId = 1

  async function rpc(method, params) {
    const id = nextId++
    const response = await request.post(endpoint, {
      headers,
      data: { jsonrpc: '2.0', id, method, params },
    })
    expect(response.status()).toBe(200)
    const message = response.headers()['content-type'].startsWith('text/event-stream')
      ? (await response.text()).split(/\r?\n\r?\n/)
          .map(event => event.split(/\r?\n/).filter(line => line.startsWith('data:'))
            .map(line => line.slice(5).trimStart()).join('\n'))
          .filter(Boolean)
          .map(data => JSON.parse(data))
          .find(value => value.id === id)
      : await response.json()
    expect(message?.id).toBe(id)
    expect(message.error).toBeUndefined()
    return message.result
  }

  const initialization = await rpc('initialize', {
    protocolVersion: '2025-11-25',
    clientInfo: { name: 'knowledge-browser-verification', version: '1.0.0' },
    capabilities: {},
  })
  expect(initialization.protocolVersion).toBe('2025-11-25')
  headers['MCP-Protocol-Version'] = initialization.protocolVersion
  const ready = await request.post(endpoint, {
    headers,
    data: { jsonrpc: '2.0', method: 'notifications/initialized' },
  })
  expect(ready.status()).toBe(202)

  const markdown = '# Original from MCP\n'
  const created = await rpc('tools/call', {
    name: 'create_knowledge',
    arguments: { title: 'Agent Article', contentMarkdown: markdown },
  })
  expect(created.isError).toBeFalsy()
  const article = created.structuredContent

  await page.goto('/')
  const tree = page.getByRole('navigation', { name: 'Knowledge tree' })
  const source = page.getByRole('textbox', { name: 'Markdown source', exact: true })
  await tree.getByRole('button', { name: 'Agent Article Revision 1' }).click()
  await expect(source).toHaveValue(markdown)
  await source.fill('Unsaved browser edit')

  const edit = '# Agent revision\n\n- Markdown with trailing spaces.  \n'
  const updated = await rpc('tools/call', {
    name: 'update_knowledge',
    arguments: {
      id: article.id,
      expectedRevisionVersion: article.currentRevision.version,
      title: 'Agent Article updated',
      contentMarkdown: edit,
    },
  })
  expect(updated.isError).toBeFalsy()
  expect(updated.structuredContent.currentRevision.version).toBe(2)

  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(page.getByRole('alert')).toContainText('now revision 2')
  await expect(source).toHaveValue('Unsaved browser edit')
  page.once('dialog', dialog => dialog.accept())
  await page.getByRole('button', { name: 'Reload server version' }).click()
  await expect(source).toHaveValue(edit)
  await expect(page.getByRole('textbox', { name: 'Title', exact: true })).toHaveValue('Agent Article updated')
  await page.getByRole('tab', { name: 'Preview', exact: true }).click()
  await expect(page.getByRole('heading', { name: 'Agent revision' })).toBeVisible()
})
