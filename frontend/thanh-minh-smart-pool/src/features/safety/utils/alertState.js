export function isRecentLiveAlert(alert, now) {
  const observed = Date.parse(alert.observedAt || alert.createdAt)
  return Number.isFinite(observed) && now - observed >= 0 && now - observed <= 120000
}

// Closing a warning must not dismiss a later escalation of the same DB row.
export const popupIdentity = alert => `${alert.id}:${alert.severity?.toUpperCase()}`

// The same row can arrive through SignalR and overlapping HTTP snapshots.
// A delayed WARNING must not replace/close its newer CRITICAL escalation.
export function mergeAlertUpdate(current, incoming) {
  if (!current) return incoming
  const rank = alert => ['CRITICAL', 'EMERGENCY'].includes(alert.severity?.toUpperCase()) ? 2 : 1
  const time = alert => Date.parse(alert.observedAt || alert.createdAt)
  if (rank(incoming) < rank(current) || time(incoming) < time(current)) return current
  return incoming
}

export function reconcilePendingAlerts(active, pending, dismissed, now) {
  const existing = new Map(active.map(a => [a.id, a]))
  const merged = new Map(existing)
  for (const alert of pending) merged.set(alert.id, mergeAlertUpdate(existing.get(alert.id), alert))
  // Absence from a list snapshot is not a terminal status. Keep visible popups
  // on their original timer; callers verify missing rows using the detail API.
  return [...merged.values()].filter(a => a.status?.toUpperCase() === 'PENDING'
    && !dismissed.has(popupIdentity(a)) && (existing.has(a.id) || isRecentLiveAlert(a, now)))
}

export function sortAlerts(alerts) {
  return [...alerts].sort((a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt)
    || a.id.localeCompare(b.id))
}

// Classify a live camera_analysis frame for a given LIVE alert so the global
// popup follows its own track. A different track must not keep an old popup
// alive forever. IDs can change on tracker resets, so an unmatched track uses
// the fallback timer rather than closing immediately.
//   'present' — the camera still flags this track: keep the popup open.
//   'cleared' — the camera reports no active risk: the alert is over, close.
//   'unknown' — another camera, or a frame that is not Connected: let the
//               fallback timer decide; never force a close on uncertain data.
export function cameraRiskState(payload, alert) {
  if (!payload?.cameraId || !alert?.cameraId
    || String(payload.cameraId).toLowerCase() !== String(alert.cameraId).toLowerCase()) return 'unknown'
  if (payload.state !== 'Connected') return 'unknown'
  const active = payload.activeRiskTrackIds || []
  const current = (payload.displayRisks ?? payload.risks ?? []).filter(risk => risk && risk.trackId)
  if (active.length === 0 && current.length === 0) return 'cleared'
  if (alert.trackId == null) return 'unknown'
  const trackId = String(alert.trackId)
  // Active IDs are latched for up to 120 seconds by the risk engine. They are
  // not proof that this person is still measured in the current frame.
  const measured = (payload.detections || []).some(detection => String(detection.trackId) === trackId)
  return current.some(risk => String(risk.trackId) === trackId)
    || measured && active.some(id => String(id) === trackId) ? 'present' : 'unknown'
}
