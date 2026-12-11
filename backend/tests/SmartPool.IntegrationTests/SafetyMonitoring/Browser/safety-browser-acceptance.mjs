// Real frontend + HTTP/JWT/Hub/PostgreSQL. Risk decisions and speech are controlled fixtures.
import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
let input = ''; for await (const chunk of process.stdin) input += chunk;
const { apiBase, token, customerToken, customerId, userId, root, output, cameraId, scenario = "full" } = JSON.parse(input);
process.env.VITE_API_BASE_URL = apiBase;
process.env.VITE_SIGNALR_HUB_URL = apiBase;
process.env.VITE_SAFETY_TEST_AUDIO = 'true';
const frontend = path.join(root, 'frontend/thanh-minh-smart-pool');
const { createServer } = await import(pathToFileURL(path.join(frontend, 'node_modules/vite/dist/node/index.js')).href);
const { chromium } = await import(pathToFileURL(process.env.SMARTPOOL_PLAYWRIGHT_MODULE || path.join(root, 'backend/.test-runtime/ui-test/node_modules/playwright-core/index.mjs')).href);
const server = await createServer({ root: frontend, mode: 'camera-test', logLevel: 'error', server: { host: '127.0.0.1', port: 0 } });
await server.listen();
const browser = await chromium.launch({ channel: 'chrome', headless: true });
const checks = []; const errors = []; let page;
try {
  const context = await browser.newContext();
  await context.addInitScript(({ token, userId }) => {
    sessionStorage.setItem('thanh-minh-auth-session', JSON.stringify({ state: { session: {
      id: userId, role: 'LIFEGUARD', roles: ['LIFEGUARD'], username: 'Safety review operator', accessToken: token,
      expiresAtUtc: new Date(Date.now() + 300000).toISOString()
    } }, version: 0 }));
    window.__spoken = [];
    Object.defineProperty(window, 'speechSynthesis', { value: { getVoices: () => [], speak: value => window.__spoken.push(value.text), cancel() {} }, configurable: true });
    window.SpeechSynthesisUtterance = class { constructor(text) { this.text = text; } };
    // Physical audio is replaced; API, Hub and database are never intercepted.
    HTMLMediaElement.prototype.play = async function () {};
  }, { token, userId });
  page = await context.newPage(); page.setDefaultTimeout(15000);
  const activationRequests = [];
  page.on('request', request => {
    if (request.method() === 'POST' && new URL(request.url()).pathname === '/api/safety-alerts/activate')
      activationRequests.push(request);
  });
  page.on('pageerror', error => errors.push(error.message));
  const url = new URL('/admin/safety/activate-alerts', server.resolvedUrls.local[0]).href;
  await page.goto(url);
  await page.getByRole('button', { name: 'KÍCH HOẠT NGAY', exact: false }).waitFor();
  const request = async endpoint => {
    const response = await fetch(apiBase + endpoint, { method: 'POST', headers: { Authorization: `Bearer ${token}` } });
    assert.equal(response.status, 200);
    const body = await response.text(); return body ? JSON.parse(body) : {};
  };
  const popup = page.getByRole('alertdialog', { name: 'Cảnh báo an toàn' });
  if (scenario === "full" || scenario === "popup-lifecycle") {
  const warning = (await request('/test/safety/risk/WARNING')).alert;
  await popup.getByText('Chú ý', { exact: true }).waitFor();
  const critical = (await request('/test/safety/risk/CRITICAL')).alert;
  assert.equal(critical.id, warning.id);
  await popup.getByText('Khẩn cấp', { exact: true }).waitFor();
  assert.equal(await popup.locator('.ant-alert').count(), 1);
  checks.push('UI-01: WARNING escalates to CRITICAL in one popup through real SignalR');
  // Wait until the browser's camera group subscription has completed using real server events.
  for (let attempt = 0; attempt < 20 && await popup.isVisible(); attempt++) {
    await request('/test/safety/clear');
    await page.waitForTimeout(100);
  }
  assert.equal(await popup.count(), 0);
  let cancelled;
  for (let attempt = 0; attempt < 50; attempt++) {
    cancelled = await fetch(`${apiBase}/api/alerts/${warning.id}`, { headers: { Authorization: `Bearer ${token}` } }).then(r => r.json());
    if (cancelled.status === 'CANCELLED') break;
    await page.waitForTimeout(100);
  }
  assert.equal(cancelled.status, 'CANCELLED');
  assert.equal(cancelled.handledBy, null);
  assert.ok(cancelled.handledAt);
  assert.equal(cancelled.incidentId, null);
  checks.push('UI-02: camera recovery persists automatic cancellation without a handler or incident');
  await page.reload();
  await page.getByRole('button', { name: 'KÍCH HOẠT NGAY', exact: false }).waitFor();
  await page.waitForTimeout(500);
  assert.equal(await popup.count(), 0, 'reload must not restore an automatically cancelled warning');
  await page.goto(new URL('/admin/safety/alerts', server.resolvedUrls.local[0]).href);
  const cancelledRow = page.getByRole('row').filter({ hasText: 'Đã hủy' });
  await cancelledRow.waitFor();
  assert.equal(await cancelledRow.getByRole('cell', { name: 'Đã hủy', exact: true }).count(), 1);
  assert.equal(await page.getByRole('cell', { name: 'CANCELLED', exact: true }).count(), 0);
  await cancelledRow.getByRole('button', { name: 'Xem chi tiết', exact: true }).click();
  const cancelledDetails = page.getByRole('dialog');
  await cancelledDetails.getByText('Hệ thống tự hủy', { exact: false }).waitFor();
  await cancelledDetails.getByRole('button', { name: 'Close', exact: true }).click();
  await page.goto(url);
  // Only a new risk episode can now be acknowledged.
  await request('/test/safety/risk/CRITICAL?episode=browser-after-auto-cancel');
  await popup.waitFor();
  await popup.getByRole('button', { name: 'Xem chi tiết', exact: true }).click();
  const dialog = page.getByRole('dialog').filter({ hasText: 'Camera LIVE' });
  await dialog.getByText('Camera A', { exact: true }).first().waitFor();
  await dialog.getByText('Chờ xử lý', { exact: true }).waitFor();
  await dialog.getByRole('button', { name: 'Xác nhận', exact: true }).click();
  await page.waitForFunction(() => window.__spoken.length === 1);
  assert.equal(await page.evaluate(() => window.__spoken[0]), 'Sự cố khẩn cấp xảy ra ở khu vực Area A.');
  await page.waitForTimeout(500);
  assert.equal(await page.evaluate(() => window.__spoken.length), 1);
  checks.push('UI-03/UI-06: modal acknowledgement reaches backend, HTTP echo and Hub produce one speech request');
  await page.goto(new URL('/admin/safety/alerts', server.resolvedUrls.local[0]).href);
  await page.getByRole('cell', { name: 'Đã tiếp nhận', exact: true }).waitFor();
  assert.equal(await page.getByRole('cell', { name: 'ACKNOWLEDGED', exact: true }).count(), 0);
  await page.getByRole('combobox', { name: 'Trạng thái cảnh báo', exact: true }).click();
  await page.locator('.ant-select-dropdown:visible .ant-select-item-option-content').getByText('Đã hủy', { exact: true }).click();
  await page.getByRole('cell', { name: 'Đã tiếp nhận', exact: true }).waitFor({ state: 'detached' });
  await page.getByRole('cell', { name: 'Đã hủy', exact: true }).waitFor();
  checks.push('UI-02: Vietnamese table/detail labels match the status filter and CANCELLED filtering returns the expired alert');
  await page.goto(url);
  }
  if (scenario === "full" || scenario === "manual-cancel") {
  await page.getByRole('button', { name: 'KÍCH HOẠT NGAY', exact: false }).click();
  const confirm = page.getByRole('dialog');
  await confirm.getByRole('button', { name: 'Huỷ', exact: true }).click();
  assert.equal(await page.locator('.alert-active-overlay').count(), 0);
  assert.equal(activationRequests.length, 0, 'cancelling confirmation must not send an activation request');
  checks.push('MAN-04: cancellation sends no activation and creates no incident');
  }
  if (scenario === "full" || scenario === "manual-confirm") {
  await page.getByRole('button', { name: 'KÍCH HOẠT NGAY', exact: false }).click();
  const saved = page.waitForResponse(response => response.url().endsWith('/api/safety-alerts/activate') && response.request().method() === 'POST');
  await page.getByRole('button', { name: 'XÁC NHẬN KÍCH HOẠT', exact: true }).click();
  await page.locator('.alert-active-overlay').waitFor(); assert.equal((await saved).status(), 200);
  // The icon contributes to the accessible name; target the actual stop button.
  await page.locator('.alert-stop-btn').click();
  assert.equal(await page.locator('.alert-active-overlay').count(), 0);
  assert.equal(activationRequests.length, 1, 'confirm and Stop must create exactly one activation request');
  checks.push('MAN-04: confirm persists one activation and Stop clears the local overlay');
  }
  if (scenario === "full" || scenario === "identity-switch") {
  const spokenBeforeSwitch = await page.evaluate(() => window.__spoken.length);
  await request('/test/safety/risk/WARNING?episode=browser-account-switch');
  await popup.waitFor();
  await page.evaluate(async ({ customerToken, customerId }) => {
    const { useAuthStore } = await import('/src/features/auth/store/authStore.js');
    useAuthStore.getState().setSession({ id: customerId, role: 'CUSTOMER', roles: ['CUSTOMER'], username: 'Customer fixture', accessToken: customerToken, expiresAtUtc: new Date(Date.now() + 300000).toISOString() });
  }, { customerToken, customerId });
  await popup.waitFor({ state: 'detached' });
  const forbidden = await fetch(`${apiBase}/api/alerts`, { headers: { Authorization: `Bearer ${customerToken}` } });
  assert.equal(forbidden.status, 403);
  await request('/test/safety/risk/CRITICAL?episode=browser-after-account-switch');
  await page.waitForTimeout(500);
  assert.equal(await popup.count(), 0, 'a later operator event must not restore a customer popup');
  assert.equal(await page.evaluate(() => window.__spoken.length), spokenBeforeSwitch, 'customer must not announce a later AI alert');
  checks.push('UI-05: switching the real frontend identity to CUSTOMER removes operator popup state');
  }
  await page.screenshot({ path: path.join(output, 'browser-safety.png'), fullPage: true });
  assert.deepEqual(errors, []);
  await fs.writeFile(path.join(output, 'browser-checks.json'), JSON.stringify({ passed: true, checks, errors,
    limitations: ['No RTSP/video or real model in this test', 'Speech and physical audio stubbed', 'Manual timeout and network-failure UI branches not covered', 'Session supplied by fixture; login form not tested; subscription transport cleanup not asserted'] }, null, 2));
  console.log(JSON.stringify({ passed: true, checks }));
} catch (error) {
  if (page) await page.screenshot({ path: path.join(output, 'browser-failure.png'), fullPage: true }).catch(() => {});
  await fs.writeFile(path.join(output, 'browser-checks.json'), JSON.stringify({ passed: false, checks, errors, failure: error.message }, null, 2));
  throw error;
} finally { await browser.close(); await server.close(); }
