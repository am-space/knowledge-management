import { Client, StreamableHTTPClientTransport } from '@modelcontextprotocol/client'
import { expect, test } from '@playwright/test'

test('shares project requirements, edits, and history between an MCP client and Chromium', async ({ page }) => {
  const client = new Client({ name: 'knowledge-browser-verification', version: '1.0.0' })
  const transport = new StreamableHTTPClientTransport(new URL('http://127.0.0.1:5081/mcp'))
  async function call(name, args) {
    const result = await client.callTool({ name, arguments: args })
    expect(result.isError).toBeFalsy()
    return result.structuredContent
  }

  try {
    await client.connect(transport)
    const { tools } = await client.listTools()
    expect(tools.map(tool => tool.name).sort()).toEqual([
      'create_knowledge', 'get_context', 'get_history', 'get_knowledge', 'get_related_knowledge',
      'link_knowledge', 'search_knowledge', 'update_knowledge',
    ])

    const project = await call('create_knowledge', {
      title: 'Release project', contentMarkdown: '# Release project\n',
    })
    const decision = await call('create_knowledge', {
      title: 'Release decision', contentMarkdown: '# Confirm a rollback rehearsal\n', parentId: project.id,
    })
    const title = 'Deployment requirement'
    const originalMarkdown = '# Deployment checks\n\nPerform a **rollback rehearsal** before launch.  \n'
    const requirement = await call('create_knowledge', {
      title, contentMarkdown: originalMarkdown, parentId: project.id,
    })
    const { id, workspaceId, currentRevision: original } = requirement
    const search = await call('search_knowledge', { q: 'perform' })
    expect(search.items).toEqual([
      expect.objectContaining({ id, workspaceId, title, revisionId: original.id, revisionVersion: 1 }),
    ])
    expect(search.items[0].excerpt).toContain('Perform a **rollback rehearsal**')
    expect(await call('get_knowledge', { id })).toEqual(requirement)
    const context = await call('get_context', { id })
    expect(context.article).toMatchObject({ id, parentId: project.id })
    expect(context.ancestors).toEqual([{ id: project.id, title: 'Release project', parentId: null }])

    const tree = page.getByRole('navigation', { name: 'Knowledge tree' })
    const source = page.getByRole('textbox', { name: 'Markdown source', exact: true })
    const save = page.getByRole('button', { name: 'Save', exact: true })
    await page.goto('/')
    await expect(page.getByRole('combobox', { name: 'Active workspace' })).toHaveValue(workspaceId)
    await tree.getByRole('button', { name: 'Expand Release project' }).click()
    await tree.getByRole('button', { name: 'Deployment requirement Revision 1' }).click()
    await expect(source).toHaveValue(originalMarkdown)
    await source.fill('Unsaved browser edit')

    const agentMarkdown = '# Agent revision\n\n- Record the rollback rehearsal.  \n'
    const { currentRevision: agentRevision } = await call('update_knowledge', {
      id, title, expectedRevisionVersion: 1, contentMarkdown: agentMarkdown,
    })
    expect(agentRevision).toMatchObject({ version: 2, contentMarkdown: agentMarkdown })
    const relation = await call('link_knowledge', { id, targetId: decision.id, type: 'depends_on' })
    expect(relation).toMatchObject({ sourceId: id, targetId: decision.id, type: 'depends_on', direction: 'outgoing' })
    const outgoing = await call('get_related_knowledge', { id })
    expect(outgoing.items).toEqual([relation])
    expect(outgoing.relatedArticles).toEqual([{ id: decision.id, title: 'Release decision' }])
    const incoming = await call('get_related_knowledge', { id: decision.id })
    expect(incoming.items).toEqual([{ ...relation, direction: 'incoming' }])
    expect((await call('get_history', { id })).items).toEqual([agentRevision, original])

    await save.click()
    await expect(page.getByRole('alert')).toContainText('now revision 2')
    await expect(source).toHaveValue('Unsaved browser edit')
    page.once('dialog', dialog => dialog.accept())
    await page.getByRole('button', { name: 'Reload server version' }).click()
    await expect(source).toHaveValue(agentMarkdown)
    await page.getByRole('tab', { name: 'Preview', exact: true }).click()
    await expect(page.getByRole('heading', { name: 'Agent revision' })).toBeVisible()

    await page.getByRole('button', { name: 'Article context', exact: true }).press('Enter')
    const contextDialog = page.getByRole('dialog', { name: 'Article context' })
    await expect(contextDialog.getByRole('button', { name: 'Release project', exact: true })).toBeVisible()
    const related = contextDialog.getByRole('region', { name: 'Related articles' })
    await expect(related.getByRole('paragraph').filter({ hasText: /^Depends on$/ })).toBeVisible()
    await expect(related.getByRole('button', { name: 'Release decision', exact: true })).toBeVisible()
    await page.keyboard.press('Escape')

    await page.getByRole('button', { name: 'Revision history', exact: true }).press('Enter')
    const historyDialog = page.getByRole('dialog', { name: 'Revision history' })
    await historyDialog.getByRole('combobox', { name: 'Compare with' }).selectOption(original.id)
    expect(await historyDialog.getByRole('region', { name: 'Markdown for revision 1' }).textContent()).toBe(originalMarkdown)
    expect(await historyDialog.getByRole('region', { name: 'Markdown for revision 2' }).textContent()).toBe(agentMarkdown)
    await page.keyboard.press('Escape')

    const humanMarkdown = agentMarkdown + '\nRehearsal verified by the release owner.\n'
    await page.getByRole('tab', { name: 'Markdown source', exact: true }).click()
    await source.fill(humanMarkdown)
    await save.click()
    await expect(page.getByText('Saved revision 3', { exact: true })).toBeVisible()

    const stale = await client.callTool({
      name: 'update_knowledge',
      arguments: { id, title, expectedRevisionVersion: 2, contentMarkdown: 'Stale agent edit' },
    })
    expect(stale.isError).toBe(true)
    expect(stale.structuredContent).toMatchObject({
      type: 'urn:knowledge:problem:revision-conflict', currentRevisionVersion: 3,
    })
    const { currentRevision: humanRevision } = await call('get_knowledge', { id })
    expect(humanRevision).toMatchObject({ version: 3, contentMarkdown: humanMarkdown })
    expect((await call('get_history', { id })).items).toEqual([humanRevision, agentRevision, original])

    const downloaded = await page.request.get(`/api/workspaces/${workspaceId}/export`)
    expect(downloaded.ok()).toBe(true)
    expect(downloaded.headers()['content-disposition']).toContain(`workspace-${workspaceId}.json`)
    const exported = await downloaded.json()
    expect(exported.formatVersion).toBe(1)
    expect(exported.articles).toContainEqual(expect.objectContaining({
      id, parentId: project.id, currentRevisionId: humanRevision.id,
    }))
    expect(exported.revisions.filter(revision => revision.nodeId === id)).toEqual(
      [original, agentRevision, humanRevision].map(revision => ({ ...revision, nodeId: id })),
    )
    expect(exported.relations).toContainEqual(expect.objectContaining({
      id: relation.id, sourceId: id, targetId: decision.id, type: 'depends_on', removedAt: null,
    }))
  } finally {
    await client.close()
  }
})
