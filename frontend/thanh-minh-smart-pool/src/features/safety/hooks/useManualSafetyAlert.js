import { useCallback, useEffect, useRef, useState } from 'react'
import { message } from 'antd'
import safetyAlertService from '../services/safetyAlertService'
import { isLocalSafetyAlertEcho, rememberLocalSafetyAlert } from '../utils/localAlertEcho'
import { useAlarmSound } from './useAlarmSound'
import { useSafetyAlertSignalR } from './useSafetyAlertSignalR'

const ALERT_DURATION_MS = 30000
const EMERGENCY = 'EMERGENCY'

// Owns manual alert timing and network delivery. The page only owns its form.
export function useManualSafetyAlert(triggeredByName) {
  const { startAlarm, stopAlarm } = useAlarmSound()
  const [activeAlert, setActiveAlert] = useState(null)
  const [loading, setLoading] = useState(false)
  const stopTimer = useRef(null)

  const showAlert = useCallback(payload => {
    setActiveAlert(payload)
    startAlarm(payload.level || EMERGENCY)
    clearTimeout(stopTimer.current)
    stopTimer.current = setTimeout(() => {
      stopAlarm()
      setActiveAlert(null)
    }, ALERT_DURATION_MS)
  }, [startAlarm, stopAlarm])

  const stopAlert = useCallback(() => {
    stopAlarm()
    setActiveAlert(null)
    clearTimeout(stopTimer.current)
    stopTimer.current = null
  }, [stopAlarm])

  const receiveAlert = useCallback(payload => {
    if (!isLocalSafetyAlertEcho(payload)) showAlert(payload)
  }, [showAlert])
  useSafetyAlertSignalR({ onAlert: receiveAlert, enabled: true })

  useEffect(() => () => {
    clearTimeout(stopTimer.current)
    stopAlarm()
  }, [stopAlarm])

  const activate = useCallback(async ({ zone, description }) => {
    setLoading(true)
    const localId = crypto.randomUUID()
    rememberLocalSafetyAlert(localId)
    const payload = { clientRequestId: localId, zone, level: EMERGENCY, description: description.trim() || null }
    // Keep playback inside the user gesture, before awaiting the server.
    showAlert({ ...payload, alertId: localId, triggeredByName, triggeredAt: new Date().toISOString() })
    try {
      await safetyAlertService.activate(payload)
      message.success('Đã kích hoạt cảnh báo khẩn cấp và lưu vào lịch sử sự cố!')
    } catch (error) {
      console.warn('[SafetyAlert] activate backend error:', error)
      message.warning(error.response?.data?.message || 'Cảnh báo khẩn cấp đang phát tại máy này (chưa thể lưu lên máy chủ).')
    } finally {
      setLoading(false)
    }
  }, [showAlert, triggeredByName])

  return { activeAlert, loading, activate, stopAlert }
}
