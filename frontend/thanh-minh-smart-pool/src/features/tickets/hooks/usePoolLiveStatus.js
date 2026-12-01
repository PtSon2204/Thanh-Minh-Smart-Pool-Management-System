import { useEffect } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { poolAccessService } from '../services/poolAccessService'
import { onPoolStatusUpdated, startSignalRConnection } from '../../../services/signalrClient'
import { useAuthStore } from '../../auth/store/authStore'

export function usePoolLiveStatus(options = {}) {
  const queryClient = useQueryClient()
  const hasToken = useAuthStore((state) => Boolean(state.session?.accessToken))
  const enabled = options.enabled ?? true

  const query = useQuery({
    queryKey: ['poolLiveStatus'],
    queryFn: poolAccessService.getLiveStatus,
    refetchInterval: 15000,
    staleTime: 5000,
    ...options,
  })

  useEffect(() => {
    if (!enabled || !hasToken) return
    void startSignalRConnection()
    return onPoolStatusUpdated(() => {
      queryClient.invalidateQueries({ queryKey: ['poolLiveStatus'] })
    })
  }, [enabled, hasToken, queryClient])

  const liveStatus = query.data
  const isMaintenance = liveStatus?.operationalStatus === 'Maintenance'

  return {
    ...query,
    liveStatus,
    isMaintenance,
    statusReason: liveStatus?.statusReason,
  }
}

export default usePoolLiveStatus
