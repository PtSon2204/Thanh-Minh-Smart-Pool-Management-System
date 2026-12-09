import test from 'node:test'
import assert from 'node:assert/strict'
import { previousSalesDate, salesComparison, peakSalesShare } from './dailySalesAnalytics.js'

test('comparison dates use calendar arithmetic across month, year, and leap-day boundaries', () => {
  assert.equal(previousSalesDate('2026-01-01'), '2025-12-31')
  assert.equal(previousSalesDate('2024-03-01'), '2024-02-29')
})
test('percentages handle positive, negative, and equal values', () => {
  assert.match(salesComparison(15, 10), /Tăng 50/)
  assert.match(salesComparison(0, 10), /Giảm 100/)
  assert.match(salesComparison(10, 10), /Không đổi/)
})
test('zero and unavailable baselines never produce an invented percentage', () => {
  assert.match(salesComparison(5, 0), /Từ 0 lên 5; không tính/)
  assert.match(salesComparison(0, 0), /Không đổi/)
  for (const baseline of [undefined, null, NaN]) assert.match(salesComparison(5, baseline), /Chưa có dữ liệu/)
  assert.match(salesComparison(undefined, 2), /Chưa có dữ liệu/)
})
test('average tickets per order uses an absolute difference', () => {
  assert.equal(salesComparison(2.5, 2, true), 'Tăng 0,5 vé/đơn so với ngày trước.')
  assert.equal(salesComparison(1, 2, true), 'Giảm 1 vé/đơn so với ngày trước.')
})
test('peak share is unavailable for an empty day', () => {
  assert.match(peakSalesShare(3, 4), /75/)
  assert.equal(peakSalesShare(0, 0), null)
  assert.equal(peakSalesShare(undefined, 10), null)
})
