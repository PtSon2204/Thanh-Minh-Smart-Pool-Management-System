export function getSessionRoles(session) {
  return (session?.roles?.length ? session.roles : [session?.role])
    .filter(Boolean).map((role) => role.toUpperCase())
}

export function hasSessionRole(session, role) {
  return getSessionRoles(session).includes(role.toUpperCase())
}

export function canPurchaseOnlineTickets(session) {
  return !session || hasSessionRole(session, 'CUSTOMER')
}

export function getDashboardNav(session) {
  if (!session || session?.mustChangePassword) return null
  const primary = session?.role?.toUpperCase()
  if (primary === 'ADMIN') return { path: '/admin', label: 'Trang quản trị' }
  if (primary === 'SALES') return { path: '/admin/tickets/pos', label: 'Bảng điều khiển bán vé' }
  if (primary === 'LIFEGUARD') return { path: '/admin/staff/schedule', label: 'Bảng điều khiển cứu hộ' }
  if (hasSessionRole(session, 'COACH')) return { path: '/coach/classes', label: 'Quản lý lớp dạy' }
  return null
}

export function getLandingPath(session) {
  if (session?.mustChangePassword) return '/doi-mat-khau'
  return getDashboardNav(session)?.path || '/'
}
