import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'

// Assert image identity by bytes: authenticated local images use blob: URLs and
// archival can switch the DTO to Cloudinary without changing the actual JPEG.
export async function assertSnapshotMatches(image, expectedUrl, apiBase, token) {
  await image.evaluate(element => element.decode())
  const displayedUrl = await image.getAttribute('src')
  const displayed = displayedUrl.startsWith('blob:')
    ? Buffer.from(await image.evaluate(async element => Array.from(new Uint8Array(
      await (await fetch(element.src)).arrayBuffer()))))
    : Buffer.from(await (await fetch(displayedUrl)).arrayBuffer())
  const expected = new URL(expectedUrl, apiBase)
  // Never forward the API access token to a public image host.
  const headers = expected.origin === new URL(apiBase).origin ? { Authorization: `Bearer ${token}` } : {}
  const response = await fetch(expected, { headers })
  assert.equal(response.status, 200)
  const expectedBytes = Buffer.from(await response.arrayBuffer())
  const hash = bytes => createHash('sha256').update(bytes).digest('hex')
  assert.equal(hash(displayed), hash(expectedBytes), 'Displayed snapshot must match the alert image')
}
