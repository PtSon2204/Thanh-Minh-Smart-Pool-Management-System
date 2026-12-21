import test from 'node:test'
import assert from 'node:assert/strict'

let instance = 0
async function prepare(offer, capabilities) {
  const { prepareCameraOffer } = await import(`../../../../../src/features/equipments/utils/cameraReceiveCapabilities.js?test=${instance++}`)
  return prepareCameraOffer(offer, capabilities)
}
const baseline = 'a=fmtp:96 packetization-mode=1;profile-level-id=42e01f;level-asymmetry-allowed=1\r\n'

test('camera advertises Level 4.0 receive capability only after a WebRTC decoding check', async () => {
  let query
  const offer = { type: 'offer', sdp: baseline }
  const result = await prepare(offer, { decodingInfo: async value => { query = value; return { supported: true } } })
  assert.equal(query.type, 'webrtc')
  assert.equal(query.video.width, 1920)
  assert.match(result.sdp, /profile-level-id=42e01f/)
  assert.match(result.sdp, /max-recv-level=e028/)
  assert.equal(offer.sdp, baseline)
})

test('camera retains the original offer when the capability API is unavailable, rejects, or reports unsupported', async () => {
  const offer = { type: 'offer', sdp: baseline }
  for (const capabilities of [{}, { decodingInfo: async () => ({ supported: false }) }, { decodingInfo: async () => { throw Error('unsupported query') } }]) {
    assert.equal(await prepare(offer, capabilities), offer)
  }
})

test('camera leaves other profiles, packetization modes and existing receive limits unchanged', async () => {
  const sdp = baseline.replace('42e01f', '64001f') + baseline.replace('packetization-mode=1', 'packetization-mode=0')
    + baseline.trimEnd() + ';max-recv-level=e029\r\n'
  assert.equal((await prepare({ type: 'offer', sdp }, { decodingInfo: async () => ({ supported: true }) })).sdp, sdp)
})

test('a stalled browser capability query cannot block opening the camera indefinitely', async () => {
  const offer = { type: 'offer', sdp: baseline }
  assert.equal(await prepare(offer, { decodingInfo: () => new Promise(() => {}) }), offer)
})
