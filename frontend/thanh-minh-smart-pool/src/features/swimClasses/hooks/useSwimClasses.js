import { useQuery } from '@tanstack/react-query'
import { swimClassService } from '../services/swimClassService'
import { classLiveQueryOptions } from './classQueryRefresh'

export function useSwimClasses(params, userId) {
  return useQuery({
    ...classLiveQueryOptions,
    queryKey: ['swim-classes', userId, params],
    queryFn: ({ signal }) => swimClassService.getClasses(params, signal),
    enabled: params.scope === 'public' || Boolean(userId),
  })
}

export function useSwimClassDetail(classId, userId, scope, refetchInterval) {
  return useQuery({
    ...classLiveQueryOptions,
    queryKey: ['swim-class-detail', userId, classId, scope],
    queryFn: ({ signal }) => swimClassService.getClassById(classId, scope, signal),
    enabled: Boolean(classId && (scope === 'public' || userId)),
    refetchInterval: refetchInterval ?? classLiveQueryOptions.refetchInterval,
    retry: (failureCount, error) => ![401, 403, 404].includes(error?.response?.status) && failureCount < 2,
  })
}
