import nodeTest from 'node:test'
import fs from 'node:fs'
import { fileURLToPath } from 'node:url'

// Test-only adapter: expanded table rows have their own stable ID and can be
// selected individually with node --test-name-pattern. Product code never imports it.
const catalog = JSON.parse(fs.readFileSync(new URL('../../../../backend/tests/Safety.TestCatalog/catalog.json', import.meta.url), 'utf8'))
export function safetyTest(fileUrl) {
  const file = fileURLToPath(fileUrl).replaceAll('\\', '/')
  const rows = catalog.cases.filter(row => row.framework === 'node' && file.endsWith('/' + row.file))
  const byName = new Map(rows.map(row => [row.method, row.id]))
  return (name, ...args) => {
    const id = byName.get(name)
    if (!id) throw new Error(`Unregistered safety scenario: ${file}: ${name}`)
    return nodeTest(`[${id}] ${name}`, ...args)
  }
}
