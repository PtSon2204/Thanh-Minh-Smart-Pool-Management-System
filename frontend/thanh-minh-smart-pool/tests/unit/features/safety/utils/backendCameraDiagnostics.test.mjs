import { safetyTest } from '../../../../support/safetyCase.mjs'
const test = safetyTest(import.meta.url)
import assert from 'node:assert/strict'
import {
  isBackendDiagnosticsEnabled,
  canDownloadBackendDiagnostics,
  backendDiagnosticsFilename,
  downloadBackendCameraDiagnostics,
} from '../../../../../src/features/safety/utils/backendCameraDiagnostics.js'
import { useAuthStore } from '../../../../../src/features/auth/store/authStore.js'

const GUID = '3fa85f64-5717-4565-b152-246e539dab8c'
const enabledEnv = { VITE_CAMERA_DIAGNOSTICS: 'true', DEV: true }

for (const { condition, env, expected } of [
  { condition: 'dev build and enabled flag', env: enabledEnv, expected: true },
  { condition: 'production build with enabled flag', env: { VITE_CAMERA_DIAGNOSTICS: 'true' }, expected: false },
  { condition: 'dev build without flag', env: { DEV: true }, expected: false },
  { condition: 'missing environment', env: undefined, expected: false },
]) test(`diagnostics environment: ${condition}`, () => {
  assert.equal(isBackendDiagnosticsEnabled(env), expected)
})

for (const { condition, session, expected } of [
  { condition: 'uppercase ADMIN', session: { role: 'ADMIN' }, expected: true },
  { condition: 'lowercase admin', session: { role: 'admin' }, expected: true },
  { condition: 'Admin in roles array', session: { roles: ['LIFEGUARD', 'Admin'] }, expected: true },
  { condition: 'LIFEGUARD without ADMIN', session: { role: 'LIFEGUARD' }, expected: false },
  { condition: 'missing session', session: null, expected: false },
]) test(`diagnostics authorization: ${condition}`, () => {
  assert.equal(canDownloadBackendDiagnostics(session), expected)
})

test('the export file name follows backend-diagnostics-{cameraId}.json', () => {
  assert.equal(backendDiagnosticsFilename(GUID), `backend-diagnostics-${GUID}.json`)
})

test('download refuses when diagnostics are disabled, even for an ADMIN', async () => {
  useAuthStore.getState().setSession({ role: 'ADMIN' })
  try {
    await assert.rejects(() => downloadBackendCameraDiagnostics(GUID, { DEV: true }), /disabled/)
  } finally {
    useAuthStore.getState().setSession(null)
  }
})

test('download refuses an unauthenticated session', async () => {
  useAuthStore.getState().setSession(null)
  await assert.rejects(() => downloadBackendCameraDiagnostics(GUID, enabledEnv), /ADMIN role required/, 'no signed-in session')
})

for (const { condition, cameraId, expected } of [
  { condition: 'malformed GUID', cameraId: 'not-a-guid', expected: /Invalid cameraId/ },
  { condition: 'missing GUID', cameraId: '', expected: /cameraId is required/ },
]) test(`download validates camera id: ${condition}`, async () => {
  useAuthStore.getState().setSession({ role: 'ADMIN' })
  try {
    await assert.rejects(() => downloadBackendCameraDiagnostics(cameraId, enabledEnv), expected)
  } finally {
    useAuthStore.getState().setSession(null)
  }
})
