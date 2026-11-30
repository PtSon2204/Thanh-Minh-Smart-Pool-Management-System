export const classLiveQueryOptions = {
  staleTime: 0,
  refetchOnMount: 'always',
  refetchOnWindowFocus: 'always',
  refetchInterval: 30_000,
}

const classQueryKeys = [
  ['swim-classes'],
  ['swim-class-detail'],
  ['my-swim-classes'],
  ['my-class-registration'],
  ['class-registrations'],
  ['my-class-attendances'],
  ['class-session-attendances'],
]

export function invalidateClassQueries(queryClient) {
  return Promise.all(classQueryKeys.map(queryKey => queryClient.invalidateQueries({ queryKey })))
}
