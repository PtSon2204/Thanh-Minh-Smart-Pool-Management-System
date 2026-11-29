import { useEffect, useRef, useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { useAuthStore } from '../../auth/store/authStore'
import { signalRIdentity } from '../../../services/signalrClient'
import { monitoringService } from '../services/monitoringService'
import { subscribeCameraAnalysis } from '../services/cameraAnalysisStream'
import { mergeCameraAnalysis } from '../utils/cameraAnalysisState'
import { LiveAlertActions } from '../utils/liveAlertActions'

export function useLiveAlertActions(alerts) {
  const client = useQueryClient()
  const identity = useAuthStore(state => signalRIdentity(state.session))
  const key = JSON.stringify(alerts.filter(alert => alert.status?.toUpperCase() === 'PENDING')
    .map(({ id, cameraId, trackId, riskEpisode, status }) => ({ id, cameraId, trackId, riskEpisode, status }))
    .sort((a, b) => String(a.id).localeCompare(String(b.id))))
  const [snapshot, setSnapshot] = useState(null)
  const tracked = useRef(null)
  useEffect(() => {
    if (!identity) { tracked.current = null; return undefined }
    let disposed = false, polling = false
    const abort = new AbortController()
    const rows = JSON.parse(key)
    const tracker = tracked.current?.identity === identity ? tracked.current.tracker : new LiveAlertActions([])
    tracker.setAlerts(rows)
    tracked.current = { identity, tracker }
    const cameras = [...new Set(rows.filter(row => row.cameraId && row.riskEpisode).map(row => row.cameraId.toLowerCase()))]
    const publish = () => {
      if (disposed) return
      const active = tracker.active()
      setSnapshot(current => current?.identity === identity && current?.key === key
        && JSON.stringify(current.active) === JSON.stringify(active) ? current : { identity, key, active })
    }
    const observe = async payload => {
      try { await tracker.observe(payload); publish() } catch { /* No verified episode: keep actions hidden. */ }
    }
    const ingest = (cameraId, payload) => {
      if (disposed) return
      const queryKey = ['safety', 'camera-analysis', cameraId]
      const merged = mergeCameraAnalysis(client.getQueryData(queryKey), payload, Date.now())
      client.setQueryData(queryKey, merged)
      void observe(merged)
    }
    const subscriptions = cameras.map(cameraId => {
      const cached = client.getQueryData(['safety', 'camera-analysis', cameraId])
      if (cached) void observe(cached)
      return subscribeCameraAnalysis(cameraId, payload => ingest(cameraId, payload))
    })
    const poll = async () => {
      if (polling || disposed) return
      polling = true
      try {
        await Promise.allSettled(cameras.map(async cameraId => ingest(cameraId,
          await monitoringService.analysis(cameraId, abort.signal))))
      } finally { polling = false }
    }
    void poll()
    const pollingTimer = setInterval(() => void poll(), 1000)
    const expiryTimer = setInterval(publish, 250)
    return () => {
      disposed = true
      abort.abort()
      subscriptions.forEach(unsubscribe => unsubscribe())
      clearInterval(pollingTimer)
      clearInterval(expiryTimer)
    }
  }, [client, identity, key])
  return snapshot?.identity === identity ? snapshot.active : {}
}
