// Component/browser regression. Snapshot HTTP is deliberately controlled; no backend is started.
import assert from 'node:assert/strict'
import fs from 'node:fs/promises'
import path from 'node:path'
import { pathToFileURL } from 'node:url'
import { assertSnapshotMatches } from './snapshot-assertions.mjs'

const root = process.cwd()
const frontend = path.join(root, 'frontend/thanh-minh-smart-pool')
const { createServer } = await import(pathToFileURL(path.join(frontend, 'node_modules/vite/dist/node/index.js')))
const { chromium } = await import(pathToFileURL(process.env.SMARTPOOL_PLAYWRIGHT_MODULE
  || path.join(root, 'backend/.test-runtime/ui-test/node_modules/playwright-core/index.mjs')))
const id = '00000000-0000-0000-0000-000000000001'
const snapshot = `/api/alerts/${id}/snapshots/00000000-0000-0000-0000-000000000002`
const nextSnapshot = snapshot.replace(/2$/, '3')
const fixture = `
import React from 'react'; import {createRoot} from 'react-dom/client';
import {QueryClient,QueryClientProvider} from '@tanstack/react-query';
import Popup from '/src/features/safety/components/GlobalAlertPopup.jsx';
import api from '/src/services/apiClient.js';
import {useAuthStore} from '/src/features/auth/store/authStore.js';
api.defaults.baseURL = location.origin;
useAuthStore.getState().setSession({role:'ADMIN',accessToken:'snapshot-test-token',expiresAtUtc:new Date(Date.now()+600000).toISOString()});
const root=createRoot(document.getElementById('root')); const client=new QueryClient();
let alert={id:'${id}',severity:'WARNING',status:'PENDING',observedAt:new Date().toISOString(),imageUrl:'${snapshot}',cameraName:'Snapshot test'};
window.updatePhoto = patch => {alert={...alert,...patch};root.render(React.createElement(QueryClientProvider,{client},React.createElement(Popup,{alert,isCritical:a=>a.severity==='CRITICAL',onDismiss:()=>{}})));};
window.updatePhoto({});`
const server = await createServer({ root: frontend, mode: 'camera-test', logLevel: 'error',
  server: { host: '127.0.0.1', port: 0, strictPort: false }, plugins: [{
    name: 'snapshot-test-fixture',
    resolveId(id) { if (id === '/snapshot-fixture.js') return '\0snapshot-fixture' },
    load(id) { if (id === '\0snapshot-fixture') return fixture },
    configureServer(server) { server.middlewares.use(async (req, res, next) => {
      if (req.url === snapshot || req.url === nextSnapshot) {
        assert.equal(req.headers.authorization, 'Bearer snapshot-test-token')
        res.setHeader('Content-Type', 'image/jpeg')
        return res.end(await fs.readFile(path.join(frontend, 'src/assets/anh-be-boi.jpg')))
      }
      if (req.url !== '/snapshot-test') return next()
      res.setHeader('Content-Type', 'text/html')
      res.end(await server.transformIndexHtml(req.url, '<div id="root"></div><script type="module" src="/snapshot-fixture.js"></script>'))
    }) },
  }] })
await server.listen()
let browser
try {
  browser = await chromium.launch({ channel: 'chrome', headless: true })
  const page = await browser.newPage()
  const errors = []
  page.on('pageerror', error => errors.push(error.message))
  const image = await fs.readFile(path.join(frontend, 'src/assets/anh-be-boi.jpg'))
  let releaseFirst, releaseNext
  const first = new Promise(resolve => { releaseFirst = resolve })
  const next = new Promise(resolve => { releaseNext = resolve })
  let requests = 0
  await page.route('**/api/alerts/**/snapshots/**', async route => {
    assert.equal(route.request().headers().authorization, 'Bearer snapshot-test-token')
    requests++
    await (route.request().url().endsWith('3') ? next : first)
    await route.fulfill({ status: 200, contentType: 'image/jpeg', body: image })
  })
  await page.goto(server.resolvedUrls.local[0] + 'snapshot-test')
  await page.waitForFunction(() => typeof window.updatePhoto === 'function')
  const popup = page.locator('.safety-global-alert')
  await popup.waitFor({ state: 'attached' })
  assert.equal(await popup.isVisible(), false, 'No popup before image is available')
  releaseFirst()
  await popup.waitFor({ state: 'visible' })
  assert.equal(await popup.locator('img').evaluate(img => img.complete && img.naturalWidth > 0), true)
  await assertSnapshotMatches(popup.locator('img'), snapshot, server.resolvedUrls.local[0], 'snapshot-test-token')
  await page.evaluate(() => window.updatePhoto({ imageUrl: 'https://example.test/archived.jpg' }))
  assert.equal(await popup.isVisible(), true)
  assert.equal(await popup.locator('img').getAttribute('src').then(src => src.startsWith('blob:')), true)
  await page.evaluate(src => window.updatePhoto({ severity: 'CRITICAL', imageUrl: src, observedAt: new Date().toISOString() }), nextSnapshot)
  await popup.waitFor({ state: 'hidden' })
  releaseNext()
  await popup.waitFor({ state: 'visible' })
  assert.equal(await popup.locator('img').evaluate(img => img.complete && img.naturalWidth > 0), true)
  assert.equal(requests, 2)
  assert.deepEqual(errors, [])
  console.log('PASS: authenticated images, popup waits for photo, archive causes no blink, escalation waits for its own photo')
} finally {
  if (browser) await browser.close()
  await server.close()
}
