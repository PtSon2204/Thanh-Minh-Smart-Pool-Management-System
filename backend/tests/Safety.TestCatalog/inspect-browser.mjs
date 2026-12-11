// Parse repository-owned browser journeys without executing their network calls.
// Select scenario guards; retain unresolved guards explicitly as conditional.
import fs from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
const root = process.argv[2];
const original = process.argv.includes('--original');
const { parse } = await import(pathToFileURL(path.join(root, 'frontend/thanh-minh-smart-pool/node_modules/acorn/dist/acorn.mjs')));
const sourceIndex = JSON.parse(fs.readFileSync(path.join(root, 'artifacts/safety-audit-2026-12-11/'+(original ? 'original-source.json' : 'current-source.json')), 'utf8'));
const output = {};
const unknown = Symbol('unknown');
for (const method of sourceIndex.methods.filter(m => /Run(CoreSafety|BrowserEdge)ScenarioAsync/.test(m.body || ''))) {
  const core = /RunCoreSafetyScenarioAsync/.test(method.body);
  const scenario = method.body.match(/RunCoreSafetyScenarioAsync\("([^"]+)"\)/)?.[1]
    || method.body.match(/scenario:\s*"([^"]+)"/)?.[1] || 'full';
  const context = { scenario, overlayOnly: /RunBrowserEdgeScenarioAsync\(true/.test(method.body),
    listActionsOnly: /listActionsOnly:\s*true/.test(method.body) };
  const file = 'backend/tests/SmartPool.IntegrationTests/SafetyMonitoring/Browser/' + (core ? 'safety-browser-acceptance.mjs' : 'safety-browser-edges.mjs');
  const source = fs.readFileSync(path.join(root, original ? 'artifacts/safety-audit-2026-12-11/baseline-source' : '', file), 'utf8');
  const tree = parse(source, { ecmaVersion: 'latest', sourceType: 'module' });
  const code = n => source.slice(n.start, n.end);
  const functions = new Map();
  function collect(n) {
    if (!n || typeof n !== 'object') return;
    if (n.type === 'FunctionDeclaration') functions.set(n.id.name, n);
    if (n.type === 'VariableDeclarator' && n.id.type === 'Identifier' && ['ArrowFunctionExpression', 'FunctionExpression'].includes(n.init?.type)) functions.set(n.id.name, n.init);
    for (const item of Object.values(n)) if (Array.isArray(item)) item.forEach(collect); else if (item && typeof item === 'object') collect(item);
  }
  collect(tree);
  function value(n) {
    if (!n) return unknown;
    if (n.type === 'Literal') return n.value;
    if (n.type === 'Identifier') return Object.hasOwn(context, n.name) ? context[n.name] : unknown;
    if (n.type === 'BinaryExpression') {
      const left = value(n.left), right = value(n.right);
      if (left === unknown || right === unknown) return unknown;
      if (['===', '=='].includes(n.operator)) return left === right;
      if (['!==', '!='].includes(n.operator)) return left !== right;
    }
    if (n.type === 'LogicalExpression') {
      const left = value(n.left), right = value(n.right);
      if (n.operator === '||' && (left === true || right === true)) return true;
      if (n.operator === '&&' && (left === false || right === false)) return false;
      if (left !== unknown && right !== unknown) return n.operator === '||' ? left || right : left && right;
    }
    return unknown;
  }
  const assertions = [], steps = [], inputs = [], helpers = new Set();
  function walk(n, guards = []) {
    if (!n || typeof n !== 'object') return;
    if (n.type === 'FunctionDeclaration' || n.type === 'ArrowFunctionExpression' || n.type === 'FunctionExpression') return;
    if (n.type === 'IfStatement') {
      const selected = value(n.test);
      if (selected !== false) walk(n.consequent, selected === unknown ? [...guards, code(n.test)] : guards);
      if (selected !== true) walk(n.alternate, selected === unknown ? [...guards, '!('+code(n.test)+')'] : guards);
      return;
    }
    if (n.type === 'CallExpression') {
      const callee = code(n.callee);
      if (callee.startsWith('assert.')) assertions.push({ code: code(n), guards });
      if (['risk', 'request', 'jsonRequest', 'api', 'newPage'].includes(callee) || /\.fill$/.test(callee)) inputs.push({ code: code(n), guards });
      if (/\.waitFor|\.fill$|\.click$|\.press$|\.goto$/.test(callee)) steps.push({ code: code(n), guards });
      if (n.callee.type === 'Identifier' && functions.has(n.callee.name) && !helpers.has(n.callee.name)) {
        helpers.add(n.callee.name);
        walk(functions.get(n.callee.name).body, [...guards, 'helper '+n.callee.name]);
      }
      // Event/route callbacks are preserved as conditional fixture code, not
      // unconditional actor assertions or business steps.
      for (const arg of n.arguments) {
        if (arg?.body && ['ArrowFunctionExpression', 'FunctionExpression'].includes(arg.type)) walk(arg.body, [...guards, 'callback '+callee]);
      }
    }
    for (const item of Object.values(n)) if (Array.isArray(item)) item.forEach(x => walk(x, guards)); else if (item && typeof item === 'object') walk(item, guards);
  }
  for (const statement of tree.body) if (statement.type === 'TryStatement') walk(statement.block);
  output[method.name] = { file, scenario, context, inputs, assertions, steps, helper_names: [...helpers] };
}
fs.writeFileSync(path.join(root, 'artifacts/safety-audit-2026-12-11/'+(original ? 'original-browser-source.json' : 'browser-source.json')), JSON.stringify(output, null, 2));
console.log('Resolved browser source guards for', Object.keys(output).length, 'journeys.');
