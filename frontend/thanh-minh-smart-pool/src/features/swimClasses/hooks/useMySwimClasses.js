import { useQuery } from '@tanstack/react-query'
import { swimClassService } from '../services/swimClassService'
import { classLiveQueryOptions } from './classQueryRefresh'

export function useMySwimClasses(params, userId) {
  return useQuery({
    ...classLiveQueryOptions,
    queryKey: ['my-swim-classes', userId, params],
    queryFn: ({ signal }) => swimClassService.getMyClasses(params, signal),
    enabled: Boolean(userId),
  })
}
