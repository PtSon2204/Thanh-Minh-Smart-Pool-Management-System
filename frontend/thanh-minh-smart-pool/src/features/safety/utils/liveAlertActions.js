import { cameraAnalysisAge, MONITORING_STALE_MS } from './cameraAnalysisState.js'

// The database appends a warning ID to this SHA-256 episode prefix. Track IDs
// alone can be reused after recovery or a worker restart.
export async function riskEpisodePrefix(cameraId, risk) {
  const bytes = new TextEncoder().encode(`${cameraId.toLowerCase()}:${risk.trackId}:${risk.episode}`)
  const digest = await crypto.subtle.digest('SHA-256', bytes)
  return btoa(String.fromCharCode(...new Uint8Array(digest)))
    .replace(/=+$/, '').replaceAll('/', '_').replaceAll('+', '-') + ':'
}

export class LiveAlertActions {
  constructor(alerts) {
    this.alerts = []
    this.until = new Map()
    this.revisions = new Map()
    this.prefixes = new Map()
    this.setAlerts(alerts)
  }

  setAlerts(alerts) {
    const signature = alert => `${alert.cameraId}:${alert.trackId}:${alert.riskEpisode}`
    const previous = new Map(this.alerts.map(alert => [alert.id, signature(alert)]))
    this.alerts = alerts.filter(alert => alert.status?.toUpperCase() === 'PENDING')
    const retained = new Set(this.alerts.filter(alert => previous.get(alert.id) === signature(alert)).map(alert => alert.id))
    for (const id of this.until.keys()) if (!retained.has(id)) this.until.delete(id)
    // Discard work from a subscription that belonged to the previous list.
    for (const [cameraId, revision] of this.revisions) this.revisions.set(cameraId, revision + 1)
  }

  async observe(payload, now = Date.now()) {
    const cameraId = payload?.cameraId?.toLowerCase()
    if (!cameraId) return
    const revision = (this.revisions.get(cameraId) || 0) + 1
    this.revisions.set(cameraId, revision)
    const age = cameraAnalysisAge(payload, now)
    if (payload.state !== 'Connected' || age >= MONITORING_STALE_MS) return
    const risks = payload.displayRisks ?? payload.risks ?? []
    const candidates = await Promise.all(risks.filter(risk => risk?.trackId != null && risk.episode).map(async risk => {
      const key = `${cameraId}:${risk.trackId}:${risk.episode}`
      if (this.prefixes.size >= 128 && !this.prefixes.has(key)) this.prefixes.clear()
      if (!this.prefixes.has(key)) this.prefixes.set(key, riskEpisodePrefix(cameraId, risk))
      return { risk, prefix: await this.prefixes.get(key) }
    }))
    if (this.revisions.get(cameraId) !== revision) return
    for (const alert of this.alerts) {
      if (alert.cameraId?.toLowerCase() !== cameraId) continue
      const own = candidates.filter(({ risk }) => String(risk.trackId) === String(alert.trackId))
      if (alert.riskEpisode && own.some(({ prefix }) => alert.riskEpisode.startsWith(prefix))) {
        this.until.set(alert.id, now - age + MONITORING_STALE_MS)
      } else if (own.length || !(payload.activeRiskTrackIds || []).some(id => String(id) === String(alert.trackId))) {
        this.until.delete(alert.id)
      }
      // Uncertain/missing measurements retain only the last verified episode's
      // short fallback window. Neither popup dismissal nor warning age affects it.
    }
  }

  active(now = Date.now()) {
    return Object.fromEntries([...this.until].filter(([, until]) => now < until).map(([id]) => [id, true]))
  }
}
