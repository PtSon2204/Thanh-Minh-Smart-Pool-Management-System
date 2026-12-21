import { safetyTest } from '../../../../support/safetyCase.mjs'
const test = safetyTest(import.meta.url)

import assert from 'node:assert/strict'

import { criticalAnnouncement } from '../../../../../src/features/safety/utils/criticalAnnouncement.js'



const confirmed = { status: 'ACKNOWLEDGED', severity: 'CRITICAL', incidentId: 'incident-a', location: 'Bể test A' }

test('TTS chỉ nhận sự cố CRITICAL đã xác nhận, dùng khu vực từ server', () => {

  assert.deepEqual(criticalAnnouncement(confirmed), { id: 'incident-a', text: 'Sự cố khẩn cấp xảy ra ở khu vực Bể test A.' })

  for (const changes of [{ status: 'PENDING' }, { status: 'CANCELLED' }, { severity: 'WARNING' },

    { incidentId: null }, { location: '' }]) {

    assert.equal(criticalAnnouncement({ ...confirmed, ...changes }), null)

  }

})
