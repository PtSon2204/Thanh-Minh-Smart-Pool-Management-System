import fs from 'node:fs'
import path from 'node:path'
import { pathToFileURL } from 'node:url'
const root = process.argv[2]
const { parse } = await import(pathToFileURL(path.join(root, 'frontend/thanh-minh-smart-pool/node_modules/acorn/dist/acorn.mjs')))
const catalog = JSON.parse(fs.readFileSync(path.join(root, 'backend/tests/Safety.TestCatalog/catalog.json'), 'utf8'))
const result = []
for (const file of new Set(catalog.cases.filter(c => c.framework === 'node').map(c => c.file))) {
  const source = fs.readFileSync(path.join(root, file), 'utf8')
  const tree = parse(source, { ecmaVersion: 'latest', sourceType: 'module' })
  const constants = new Map()
  for (const statement of tree.body) if (statement.type === 'VariableDeclaration')
    for (const d of statement.declarations) if (d.id.type === 'Identifier') constants.set(d.id.name, d.init)
  const code = n => source.slice(n.start, n.end)
  function value(n, env, seen = new Set()) {
    if (!n) return null
    if (n.type === 'Literal') return n.regex ? { regex: code(n) } : n.value
    if (n.type === 'Identifier') {
      if (Object.hasOwn(env, n.name)) return env[n.name]
      if (n.name === 'undefined') return { expression: 'undefined' }
      if (constants.has(n.name) && !seen.has(n.name)) return value(constants.get(n.name), env, new Set([...seen, n.name]))
      return { expression: code(n) }
    }
    if (n.type === 'ArrayExpression') return n.elements.map(e => value(e, env, seen))
    if (n.type === 'ObjectExpression') return Object.fromEntries(n.properties.filter(p => p.type === 'Property').map(p => [p.key.name ?? p.key.value, value(p.value, env, seen)]))
    if (n.type === 'TemplateLiteral') return n.quasis.map((q, i) => q.value.cooked + (i < n.expressions.length ? value(n.expressions[i], env, seen) : '')).join('')
    if (n.type === 'CallExpression' && code(n.callee) === 'JSON.stringify') return JSON.stringify(value(n.arguments[0], env, seen))
    return { expression: code(n) }
  }
  function walk(node, env = {}) {
    if (!node || typeof node !== 'object') return
    if (node.type === 'ForOfStatement') {
      const rows = value(node.right, env)
      if (!Array.isArray(rows)) throw Error(`Nonliteral test table requires review: ${file}: ${code(node.right)}`)
      for (const row of rows) {
        const binding = node.left.declarations[0].id
        const local = { ...env }
        if (binding.type === 'Identifier') local[binding.name] = row
        else for (const property of binding.properties) local[property.value.name] = row[property.key.name]
        walk(node.body, local)
      }
      return
    }
    if (node.type === 'CallExpression' && node.callee.type === 'Identifier' && node.callee.name === 'test') {
      const name = value(node.arguments[0], env)
      if (typeof name !== 'string') throw Error(`Unresolved test name in ${file}`)
      const entry = catalog.cases.find(c => c.framework === 'node' && c.file === file && c.method === name)
      if (!entry) throw Error(`Unregistered ${name}`)
      const callback = node.arguments.find(n => ['ArrowFunctionExpression', 'FunctionExpression'].includes(n.type))
      const assertions = [], declarations = [], calls = [], helperAssertions = []
      function inspect(n) {
        if (!n || typeof n !== 'object') return
        if (n.type === 'VariableDeclarator' && n.id.type === 'Identifier' && n.init && !/expected/i.test(n.id.name)) declarations.push({ name: n.id.name, expression: code(n.init) })
        if (n.type === 'CallExpression') {
          if (code(n.callee).startsWith('assert.')) assertions.push(code(n))
          else calls.push(code(n))
          if (n.callee.type === 'Identifier' && constants.has(n.callee.name)) {
            const helper = constants.get(n.callee.name)
            if (['ArrowFunctionExpression','FunctionExpression'].includes(helper.type)) {
              const helperCode=code(helper)
              if (helperCode.includes('assert.')) helperAssertions.push({call:code(n), helper:n.callee.name, code:helperCode})
            }
          }
        }
        for (const child of Object.values(n)) if (Array.isArray(child)) child.forEach(inspect); else if (child && typeof child === 'object') inspect(child)
      }
      inspect(callback)
      const data = Object.fromEntries(Object.entries(env).filter(([key]) => !/expected|valid|accepted/.test(key)))
      const expected = Object.fromEntries(Object.entries(env).filter(([key]) => /expected|valid|accepted/.test(key)))
      result.push({ id: entry.id, file, line: source.slice(0, node.start).split('\n').length, name, data, expected, declarations, calls, assertions, helper_assertions:helperAssertions, code: code(node),
        helpers: tree.body.filter(n => ['FunctionDeclaration','VariableDeclaration'].includes(n.type)).map(code) })
      return
    }
    for (const child of Object.values(node)) if (Array.isArray(child)) child.forEach(n => walk(n, env)); else if (child && typeof child === 'object') walk(child, env)
  }
  walk(tree)
}
if (result.length !== catalog.cases.filter(c => c.framework === 'node').length) throw Error('Node source/registry row count mismatch')
fs.writeFileSync(path.join(root, 'artifacts/safety-test-standardization/node-source.json'), JSON.stringify(result, null, 2))
console.log(`Resolved ${result.length} frontend rows and their exact table inputs/assertions.`)
