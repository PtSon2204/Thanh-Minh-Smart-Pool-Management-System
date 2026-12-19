import { useEffect, useState } from 'react'
import { getAlarmPlaying, playGlobalAlarm, stopGlobalAlarm, subscribeAlarm } from '../services/alarmPlayer'

// These exports keep manual alerts and global AI popups on one audio channel.
export { playGlobalAlarm, stopGlobalAlarm } from '../services/alarmPlayer'

export function useAlarmSound() {
  const [isPlaying, setIsPlaying] = useState(getAlarmPlaying)
  useEffect(() => subscribeAlarm(setIsPlaying), [])
  return { isPlaying, startAlarm: playGlobalAlarm, stopAlarm: stopGlobalAlarm }
}
