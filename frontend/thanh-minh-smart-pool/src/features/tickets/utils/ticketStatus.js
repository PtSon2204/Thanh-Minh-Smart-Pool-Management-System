const POOL_ACCESS_REASON_LABELS = Object.freeze({
  Allowed: 'Vào bể thành công',
  TicketNotFound: 'Không tìm thấy vé',
  TicketInactive: 'Vé không còn hiệu lực',
  TicketTypeInactive: 'Loại vé hiện không hoạt động',
  IssueDateInFuture: 'Vé chưa đến ngày sử dụng',
  MonthlyExpiryMissing: 'Vé tháng thiếu ngày hết hạn',
  TicketExpired: 'Vé đã hết hạn',
  InsufficientEntries: 'Vé lượt đã hết lượt vào bể',
  InsufficientEntriesForRequest: 'Số lượt còn lại không đủ',
  DuplicateScan: 'Vé vừa được quét',
  AlreadyEnteredToday: 'Vé tháng đã vào bể hôm nay',
  PoolMaintenance: 'Bể bơi đang bảo trì, tạm dừng lượt vào',
  UnsupportedCategory: 'Phân loại vé không được hỗ trợ',
})

function field(obj, camelKey, pascalKey) {
  return obj?.[camelKey] ?? obj?.[pascalKey]
}

export function isTicketUsed(ticket) {
  const status = String(field(ticket, 'status', 'Status') || '').toUpperCase()
  if (status === 'USED') return true

  const category = field(ticket, 'ticketCategory', 'TicketCategory') ?? field(ticket, 'category', 'Category')
  const remaining = field(ticket, 'remainingEntries', 'RemainingEntries')
  return category === 'VE_LUOT' && remaining !== undefined && remaining !== null && remaining <= 0
}

export function isTicketExpired(ticket, nowMs = Date.now(), reason = null) {
  if (isTicketUsed(ticket)) return false
  if (reason === 'TicketExpired') return true

  const serverFlag = field(ticket, 'isExpired', 'IsExpired')
  if (serverFlag === true) return true

  const status = String(field(ticket, 'status', 'Status') || '').toUpperCase()
  if (status === 'EXPIRED') return true

  const expiryDate = field(ticket, 'expiryDate', 'ExpiryDate')
  if (!expiryDate) return false
  const expiryMs = Date.parse(expiryDate)
  return !Number.isNaN(expiryMs) && expiryMs <= nowMs
}

export function isTicketArchived(ticket, nowMs = Date.now()) {
  return isTicketUsed(ticket) || isTicketExpired(ticket, nowMs)
}

export function getTicketCategoryLabel(category) {
  if (category === 'VE_THANG') return 'Vé tháng'
  if (category === 'VE_LUOT') return 'Vé lượt'
  return 'Vé vào bể'
}

export function getPoolAccessReasonLabel(reasonOrMessage, fallback = 'Bị từ chối') {
  if (!reasonOrMessage) return fallback
  return POOL_ACCESS_REASON_LABELS[reasonOrMessage] || reasonOrMessage
}

export function getTicketStatusMeta(ticket, reason = null, nowMs = Date.now()) {
  if (isTicketUsed(ticket)) {
    return { label: 'Đã sử dụng', color: 'blue' }
  }
  if (isTicketExpired(ticket, nowMs, reason)) {
    return { label: 'Đã hết hạn', color: 'error' }
  }

  const status = String(field(ticket, 'status', 'Status') || '').toUpperCase()
  if (status === 'ACTIVE') {
    return { label: 'Còn hiệu lực', color: 'success' }
  }
  return { label: field(ticket, 'status', 'Status') || 'Không xác định', color: 'default' }
}
