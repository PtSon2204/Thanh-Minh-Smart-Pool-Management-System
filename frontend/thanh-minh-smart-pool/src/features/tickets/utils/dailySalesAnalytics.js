const numberFormat = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 2 })
const percentFormat = new Intl.NumberFormat('vi-VN', { style: 'percent', maximumFractionDigits: 1 })

export function previousSalesDate(date) {
  const value = new Date(`${date}T00:00:00Z`)
  value.setUTCDate(value.getUTCDate() - 1)
  return value.toISOString().slice(0, 10)
}

// An absent baseline is not zero. A zero baseline cannot produce a percentage increase.
export function salesComparison(current, previous, absolute = false) {
  if (!Number.isFinite(current) || !Number.isFinite(previous)) return 'Chưa có dữ liệu để so sánh.'
  const difference = current - previous
  if (difference === 0) return 'Không đổi so với ngày trước.'
  const direction = difference > 0 ? 'Tăng' : 'Giảm'
  if (absolute) return `${direction} ${numberFormat.format(Math.abs(difference))} vé/đơn so với ngày trước.`
  if (previous === 0) return `Từ 0 lên ${numberFormat.format(current)}; không tính tỷ lệ phần trăm.`
  return `${direction} ${percentFormat.format(Math.abs(difference) / previous)} so với ngày trước.`
}

export function peakSalesShare(peakTickets, totalTickets) {
  if (!Number.isFinite(peakTickets) || !Number.isFinite(totalTickets) || totalTickets <= 0) return null
  return percentFormat.format(peakTickets / totalTickets)
}
