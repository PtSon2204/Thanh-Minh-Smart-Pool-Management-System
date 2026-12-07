import test from 'node:test'
import assert from 'node:assert/strict'
import {
  getPoolAccessReasonLabel,
  getTicketCategoryLabel,
  getTicketStatusMeta,
  isTicketArchived,
  isTicketExpired,
  isTicketUsed,
} from './ticketStatus.js'

const NOW_MS = Date.parse('2026-12-07T06:00:00Z')

test('archived and expired detection handles unknown category, monthly tickets, and server flags', () => {
  const deletedTypeExpired = {
    ticketName: 'Unknown',
    ticketCategory: '',
    status: 'Active',
    expiryDate: '2026-11-28T06:00:00Z',
    isExpired: true,
  }
  assert.equal(isTicketExpired(deletedTypeExpired, NOW_MS), true)
  assert.equal(isTicketArchived(deletedTypeExpired, NOW_MS), true)

  const expiredMonthly = {
    ticketCategory: 'VE_THANG',
    status: 'ACTIVE',
    expiryDate: '2026-11-30T00:00:00Z',
  }
  assert.equal(isTicketExpired(expiredMonthly, NOW_MS), true)
  assert.equal(isTicketArchived(expiredMonthly, NOW_MS), true)

  const usedTicket = {
    ticketCategory: 'VE_LUOT',
    status: 'Used',
    expiryDate: '2026-11-20T00:00:00Z',
  }
  assert.equal(isTicketUsed(usedTicket), true)
  assert.equal(isTicketExpired(usedTicket, NOW_MS), false)
  assert.equal(isTicketArchived(usedTicket, NOW_MS), true)

  const exhaustedMultiEntry = {
    ticketCategory: 'VE_LUOT',
    status: 'Active',
    remainingEntries: 0,
    expiryDate: null,
  }
  assert.equal(isTicketArchived(exhaustedMultiEntry, NOW_MS), true)

  const activeTicket = {
    ticketCategory: 'VE_LUOT',
    status: 'Active',
    remainingEntries: 1,
    expiryDate: '2026-12-08T06:00:00Z',
    isExpired: false,
  }
  assert.equal(isTicketArchived(activeTicket, NOW_MS), false)
})

test('status meta and labels render Vietnamese labels instead of raw codes', () => {
  assert.deepEqual(
    getTicketStatusMeta({ status: 'Active', expiryDate: '2026-11-28T06:00:00Z' }, 'TicketExpired', NOW_MS),
    { label: 'Đã hết hạn', color: 'error' },
  )
  assert.equal(getTicketCategoryLabel(''), 'Vé vào bể')
  assert.equal(getPoolAccessReasonLabel('TicketExpired'), 'Vé đã hết hạn')
  assert.equal(getPoolAccessReasonLabel('TicketTypeInactive'), 'Loại vé hiện không hoạt động')
})
