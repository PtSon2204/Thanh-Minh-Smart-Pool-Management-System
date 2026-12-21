import { safetyTest } from '../../../../support/safetyCase.mjs'
const test = safetyTest(import.meta.url)
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import vm from 'node:vm'
import { createHash } from 'node:crypto'
import { LiveAlertActions } from '../../../../../src/features/safety/utils/liveAlertActions.js'
import { mergeCameraAnalysis } from '../../../../../src/features/safety/utils/cameraAnalysisState.js'

function fixture() {
  const now = Date.now()
  const row = { id: 'a', cameraId: 'cam', trackId: '7', status: 'PENDING',
    riskEpisode: createHash('sha256').update('cam:7:episode').digest('base64url') + ':id' }
  const frame = { cameraId: 'cam', state: 'Connected', observedAt: new Date(now).toISOString(),
    serverTime: new Date(now).toISOString(), activeRiskTrackIds: ['7'], displayRisks: [{ trackId: '7', episode: 'episode' }] }
  const cache = new Map(), listeners = new Map(), timers = new Map(), cleanups = []
  let snapshot = null, unsubscribed = 0, resolveHttp, httpSignal
  const http = new Promise(resolve => { resolveHttp = resolve })
  const client = { getQueryData: key => cache.get(JSON.stringify(key)),
    setQueryData: (key, value) => cache.set(JSON.stringify(key), value) }
  const context = { Date, JSON, Set, Promise, AbortController, LiveAlertActions, mergeCameraAnalysis,
    useQueryClient: () => client, useAuthStore: selector => selector({ session: { id: 'operator' } }),
    signalRIdentity: session => session.id,
    useState: () => [null, update => { snapshot = update(snapshot) }], useRef: value => ({ current: value }), useEffect: fn => cleanups.push(fn()),
    subscribeCameraAnalysis: (id, listener) => { listeners.set(id, listener); return () => { listeners.delete(id); unsubscribed++ } },
    monitoringService: { analysis: (_id, signal) => { httpSignal = signal; return http } },
    setInterval: (fn, delay) => { timers.set(delay, fn); return delay }, clearInterval: id => timers.delete(id),
  }
  const source = readFileSync(new URL('../../../../../src/features/safety/hooks/useLiveAlertActions.js', import.meta.url), 'utf8')
    .replace(/^import[^\n]*\r?\n/gm, '').replace('export function ', 'function ')
  vm.createContext(context)
  vm.runInContext(source, context)
  context.useLiveAlertActions([row, { ...row, id: 'b' }])
  return { listeners, timers, frame, resolveHttp, snapshot: () => snapshot, unsubscribed: () => unsubscribed,
    signal: () => httpSignal, close: () => cleanups.forEach(fn => fn?.()) }
}

const settle = () => new Promise(resolve => setTimeout(resolve, 20))
async function waitFor(condition) {
  const deadline = Date.now() + 2000
  while (!condition()) {
    assert.ok(Date.now() < deadline, 'Expected camera activity was not published')
    await settle()
  }
}

test('the list owns one camera subscription for multiple warnings and stays actionable until live recovery', async () => {
  const f = fixture()
  try {
    assert.equal(f.listeners.size, 1)
    f.listeners.get('cam')(f.frame)
    await waitFor(() => f.snapshot()?.active.a === true)
    assert.equal(f.snapshot().active.a, true)
    assert.equal(f.snapshot().active.b, true)
    f.listeners.get('cam')({ ...f.frame, displayRisks: [], activeRiskTrackIds: [] })
    await waitFor(() => Object.keys(f.snapshot()?.active || {}).length === 0)
    assert.deepEqual(Object.keys(f.snapshot().active), [])
  } finally { f.close() }
  assert.equal(f.unsubscribed(), 1)
  assert.equal(f.timers.size, 0)
  assert.equal(f.signal().aborted, true)
})

test('leaving the list aborts polling and ignores a late HTTP response', async () => {
  const f = fixture()
  f.close()
  f.resolveHttp(f.frame)
  await settle()
  assert.equal(f.snapshot(), null)
  assert.equal(f.signal().aborted, true)
  assert.equal(f.listeners.size, 0)
})
