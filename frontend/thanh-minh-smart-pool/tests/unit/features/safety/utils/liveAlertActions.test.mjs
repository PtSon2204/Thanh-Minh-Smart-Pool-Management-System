import { safetyTest } from '../../../../support/safetyCase.mjs'
const test = safetyTest(import.meta.url)
import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { LiveAlertActions } from '../../../../../src/features/safety/utils/liveAlertActions.js'

const now = Date.parse('2026-11-29T06:00:00Z')
const risk = { trackId: '7', episode: 'episode-a', severity: 'CRITICAL' }
const warning = (id = 'a', extra = {}) => ({ id, cameraId: 'cam-1', trackId: '7', status: 'PENDING',
  createdAt: new Date(now - 3600000).toISOString(),
  riskEpisode: createHash('sha256').update('cam-1:7:episode-a').digest('base64url') + ':warning-id', ...extra })
const frame = (at, extra = {}) => ({ cameraId: 'cam-1', state: 'Connected', receivedAt: at,
  observedAt: new Date(at).toISOString(), serverTime: new Date(at).toISOString(),
  activeRiskTrackIds: ['7'], displayRisks: [risk], ...extra })

test('an old pending warning remains actionable while its own episode continues, independent of popup dismissal', async () => {
  const tracker = new LiveAlertActions([warning()])
  await tracker.observe(frame(now), now)
  assert.deepEqual(tracker.active(now), { a: true })
  // Popup visibility is not an input. Repeated live evidence renews the window.
  await tracker.observe(frame(now + 20000), now + 20000)
  assert.deepEqual(tracker.active(now + 29000), { a: true })
})

test('ending one track removes its actions even when another incident on that camera continues', async () => {
  const tracker = new LiveAlertActions([warning()])
  await tracker.observe(frame(now), now)
  await tracker.observe(frame(now + 100, { activeRiskTrackIds: ['9'], displayRisks: [{ ...risk, trackId: '9' }] }), now + 100)
  assert.deepEqual(tracker.active(now + 100), {})
})

test('cleared risk leaves a pending warning view-only, and a new episode reusing its track does not revive it', async () => {
  const tracker = new LiveAlertActions([warning()])
  await tracker.observe(frame(now), now)
  await tracker.observe(frame(now + 100, { activeRiskTrackIds: [], displayRisks: [] }), now + 100)
  assert.deepEqual(tracker.active(now + 100), {})
  await tracker.observe(frame(now + 200, { displayRisks: [{ ...risk, episode: 'episode-b' }] }), now + 200)
  assert.deepEqual(tracker.active(now + 200), {})
})

test('unknown/offline data expires from the last verified observation, not the warning creation time', async () => {
  const tracker = new LiveAlertActions([warning()])
  await tracker.observe(frame(now), now)
  await tracker.observe(frame(now + 1000, { state: 'CameraOffline' }), now + 1000)
  assert.deepEqual(tracker.active(now + 9999), { a: true })
  assert.deepEqual(tracker.active(now + 10000), {})
  await tracker.observe(frame(now), now + 20000)
  assert.deepEqual(tracker.active(now + 20000), {})
})

test('handled warnings, unmatched cameras and unverified legacy episodes cannot expose actions', async () => {
  const tracker = new LiveAlertActions([warning('ack', { status: 'ACKNOWLEDGED' }),
    warning('cancel', { status: 'CANCELLED' }), warning('other', { cameraId: 'cam-2' }), warning('legacy', { riskEpisode: null })])
  await tracker.observe(frame(now), now)
  assert.deepEqual(tracker.active(now), {})
})

test('a cleared observation wins over an earlier in-flight episode hash', async () => {
  const tracker = new LiveAlertActions([warning()])
  const pending = tracker.observe(frame(now), now)
  await tracker.observe(frame(now + 100, { activeRiskTrackIds: [], displayRisks: [] }), now + 100)
  await pending
  assert.deepEqual(tracker.active(now + 100), {})
})

test('a new list row does not erase a continuing warning during a brief measurement gap', async () => {
  const tracker = new LiveAlertActions([warning()])
  await tracker.observe(frame(now), now)
  tracker.setAlerts([warning('new', { trackId: '9' }), warning()])
  await tracker.observe(frame(now + 1000, { displayRisks: [] }), now + 1000)
  assert.deepEqual(tracker.active(now + 9999), { a: true })
  assert.deepEqual(tracker.active(now + 10000), {})
  tracker.setAlerts([warning('a', { status: 'ACKNOWLEDGED' })])
  assert.deepEqual(tracker.active(now + 2000), {})
})

test('list refresh cannot carry active state across a changed episode or an in-flight old subscription', async () => {
  const tracker = new LiveAlertActions([warning()])
  await tracker.observe(frame(now), now)
  const oldFrame = tracker.observe(frame(now + 100), now + 100)
  tracker.setAlerts([warning('a', { riskEpisode: 'new-episode-key:' })])
  await oldFrame
  assert.deepEqual(tracker.active(now + 100), {})
})
