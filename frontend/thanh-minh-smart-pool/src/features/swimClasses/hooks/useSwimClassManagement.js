import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { swimClassService } from '../services/swimClassService'
import { useAuthStore } from '../../auth/store/authStore'
import { invalidateClassQueries } from './classQueryRefresh'

export function useSwimClassCoaches(enabled) {
  const session = useAuthStore(state => state.session)
  return useQuery({
    queryKey: ['swim-class-coaches', session?.id],
    queryFn: async () => [{ userId: session.id, username: session.username }],
    staleTime: 60_000,
    enabled: Boolean(enabled && session?.id),
  })
}

export function useCreateSwimClass() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: swimClassService.createClass,
    onSuccess: () => invalidateClassQueries(queryClient),
  })
}

export function useUpdateSwimClass() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: ({ classId, payload }) => swimClassService.updateClass(classId, payload),
    onSuccess: () => invalidateClassQueries(queryClient),
  })
}

export function useUpdateClassSession() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: ({ classId, sessionId, payload }) => swimClassService.updateSession(classId, sessionId, payload),
    onSuccess: () => invalidateClassQueries(queryClient),
  })
}

function useInvalidateStoppedClass(mutationFn) {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn,
    onSuccess: () => invalidateClassQueries(queryClient),
  })
}

export function useCancelClassSession() {
  return useInvalidateStoppedClass(({ classId, sessionId, payload }) =>
    swimClassService.cancelSession(classId, sessionId, payload))
}

export function useDeactivateSwimClass() {
  return useInvalidateStoppedClass(({ classId, payload }) =>
    swimClassService.deactivate(classId, payload))
}

export function useCreateClassSessions() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: ({ classId, sessions }) => swimClassService.createSessions(classId, sessions),
    onSuccess: () => invalidateClassQueries(queryClient),
  })
}

export function useActivateSwimClass() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: swimClassService.activate,
    onSuccess: () => invalidateClassQueries(queryClient),
  })
}
