import { safetyTest } from '../../../../support/safetyCase.mjs'
const test = safetyTest(import.meta.url)
import assert from 'node:assert/strict'
import { normalizeCameraSearch, validateCameraSearch } from '../../../../../src/features/safety/utils/cameraSearch.js'

for (const value of ['Camera demo', 'phía bên phải', 'mét 7', 'ca', '12'])
test(`camera search accepts name or location ${JSON.stringify(value)}`, () => {
  assert.equal(validateCameraSearch(value), null)
})

test('camera search normalization removes embedded whitespace', () => {
  assert.equal(normalizeCameraSearch('  ca\tmera \n 2 '), 'camera2')
})

for (const value of ['t', ' t ', '7', ' t ! ', '%_', '!?'])
test(`camera search rejects short or punctuation input ${JSON.stringify(value)}`, () => {
  assert.ok(validateCameraSearch(value), value)
})

for (const value of ['', ' ', ' \t\n ', '\u00a0\u3000'])
test(`camera search requires a nonblank submission ${JSON.stringify(value)}`, () => {
  assert.equal(validateCameraSearch(value), 'Vui lòng nhập tên hoặc vị trí camera trước khi tìm kiếm.')
})

test('camera search normalization removes whitespace-only input', () => {
  assert.equal(normalizeCameraSearch(' \t\n '), '')
})

test('camera search accepts 200 characters excluding whitespace', () => {
  assert.equal(validateCameraSearch('a '.repeat(200)), null)
})

test('camera search rejects 201 characters', () => {
  assert.ok(validateCameraSearch('a'.repeat(201)))
})
