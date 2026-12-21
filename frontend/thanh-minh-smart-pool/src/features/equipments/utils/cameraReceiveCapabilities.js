let receive1080p

async function supports1080p(capabilities) {
  if (!capabilities?.decodingInfo) return false
  let timer
  try {
    const result = await Promise.race([
      capabilities.decodingInfo({ type: 'webrtc', video: {
        contentType: 'video/H264;profile-level-id=42e028;packetization-mode=1;level-asymmetry-allowed=1',
        width: 1920, height: 1080, framerate: 30, bitrate: 20000000,
      } }),
      new Promise(resolve => { timer = setTimeout(() => resolve({ supported: false }), 1000) }),
    ])
    return result.supported === true
  } catch { return false } finally { clearTimeout(timer) }
}

export async function prepareCameraOffer(offer, capabilities = globalThis.navigator?.mediaCapabilities) {
  // Retain the browser's default send/receive profile. Only advertise the higher
  // receive limit after the browser confirms this WebRTC decoding configuration.
  receive1080p ??= supports1080p(capabilities)
  if (!await receive1080p) return offer
  const sdp = offer.sdp.replace(/^a=fmtp:\d+ [^\r\n]+/gm, line => {
    if (!/packetization-mode=1(?:;|\s|$)/i.test(line) || !/level-asymmetry-allowed=1(?:;|\s|$)/i.test(line)) return line
    const profile = line.match(/profile-level-id=42[ec]0([\da-f]{2})(?:;|\s|$)/i)
    if (!profile || Number.parseInt(profile[1], 16) >= 40 || /max-recv-level=/i.test(line)) return line
    return `${line};max-recv-level=e028`
  })
  return { type: offer.type, sdp }
}
