import test from 'node:test'
import assert from 'node:assert/strict'
import {
  canPurchaseOnlineTickets,
  getDashboardNav,
  getLandingPath,
  getSessionRoles,
  hasSessionRole,
} from './sessionRoles.js'

test('getDashboardNav resolves dashboard path and label for staff and coach roles', () => {
  assert.deepEqual(getDashboardNav({ role: 'SALES', roles: ['SALES'] }), {
    path: '/admin/tickets/pos',
    label: 'Bảng điều khiển bán vé',
  })
  assert.deepEqual(getDashboardNav({ role: 'LIFEGUARD', roles: ['LIFEGUARD'] }), {
    path: '/admin/staff/schedule',
    label: 'Bảng điều khiển cứu hộ',
  })
  assert.deepEqual(getDashboardNav({ role: 'ADMIN', roles: ['ADMIN'] }), {
    path: '/admin',
    label: 'Trang quản trị',
  })
  assert.deepEqual(getDashboardNav({ role: 'CUSTOMER', roles: ['CUSTOMER', 'COACH'] }), {
    path: '/coach/classes',
    label: 'Quản lý lớp dạy',
  })
  assert.equal(getDashboardNav({ role: 'CUSTOMER', roles: ['CUSTOMER'] }), null)
  assert.equal(getDashboardNav(null), null)
  assert.equal(getDashboardNav({ role: 'SALES', mustChangePassword: true }), null)
})

test('getLandingPath maps restricted and role sessions accurately', () => {
  assert.equal(getLandingPath({ role: 'SALES', mustChangePassword: true }), '/doi-mat-khau')
  assert.equal(getLandingPath({ role: 'SALES' }), '/admin/tickets/pos')
  assert.equal(getLandingPath({ role: 'LIFEGUARD' }), '/admin/staff/schedule')
  assert.equal(getLandingPath({ role: 'ADMIN' }), '/admin')
  assert.equal(getLandingPath({ role: 'CUSTOMER' }), '/')
  assert.equal(getLandingPath(null), '/')
})

test('canPurchaseOnlineTickets allows guests and CUSTOMER roles, blocks staff roles', () => {
  assert.equal(canPurchaseOnlineTickets(null), true)
  assert.equal(canPurchaseOnlineTickets({ role: 'CUSTOMER', roles: ['CUSTOMER'] }), true)
  assert.equal(canPurchaseOnlineTickets({ role: 'CUSTOMER', roles: ['CUSTOMER', 'COACH'] }), true)
  assert.equal(canPurchaseOnlineTickets({ role: 'SALES', roles: ['SALES'] }), false)
  assert.equal(canPurchaseOnlineTickets({ role: 'LIFEGUARD', roles: ['LIFEGUARD'] }), false)
  assert.equal(canPurchaseOnlineTickets({ role: 'ADMIN', roles: ['ADMIN'] }), false)
  assert.equal(canPurchaseOnlineTickets({ role: 'COACH', roles: ['COACH'] }), false)
  assert.equal(hasSessionRole({ role: 'sales' }, 'SALES'), true)
  assert.deepEqual(getSessionRoles({ role: 'sales' }), ['SALES'])
})
