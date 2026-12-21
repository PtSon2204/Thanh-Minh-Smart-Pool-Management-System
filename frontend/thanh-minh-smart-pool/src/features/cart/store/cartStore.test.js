import test, { beforeEach } from 'node:test'
import assert from 'node:assert/strict'

const storage = new Map()
globalThis.sessionStorage = {
  getItem: (key) => storage.get(key) ?? null,
  setItem: (key, value) => storage.set(key, String(value)),
  removeItem: (key) => storage.delete(key),
  clear: () => storage.clear(),
}

const { useCartStore } = await import('./cartStore.js')

const ticketA = { id: 'ticket-a', name: 'Vé lượt', price: 50000 }
const ticketB = { id: 'ticket-b', name: 'Vé tháng', price: 300000 }

beforeEach(() => {
  storage.clear()
  useCartStore.setState({ items: [], isCartOpen: false })
})

test('UTCID01 (N) - Thêm vé mới -> Mặc định số lượng 1, có lineId và mở giỏ', () => {
  useCartStore.getState().addToCart(ticketA)

  const items = useCartStore.getState().items
  assert.equal(items.length, 1)
  assert.ok(items[0].lineId)
  assert.deepEqual(items[0], { ...ticketA, lineId: items[0].lineId, quantity: 1 })
  assert.equal(useCartStore.getState().isCartOpen, true)
})

test('UTCID02 (N) - Thêm vé đã có -> Cộng số lượng vào dòng hiện tại', () => {
  const { addToCart } = useCartStore.getState()
  addToCart({ ...ticketA, quantity: 2 })
  addToCart({ ...ticketA, quantity: 3 })

  const items = useCartStore.getState().items
  assert.equal(items.length, 1)
  assert.equal(items[0].quantity, 5)
})

test('UTCID03 (N) - Xóa vé theo lineId -> Chỉ loại dòng có lineId tương ứng', () => {
  useCartStore.setState({
    items: [
      { ...ticketA, lineId: 'line-a', quantity: 1 },
      { ...ticketB, lineId: 'line-b', quantity: 2 },
    ]
  })

  useCartStore.getState().removeFromCart('line-a')

  assert.deepEqual(useCartStore.getState().items, [{ ...ticketB, lineId: 'line-b', quantity: 2 }])
})

test('UTCID04 (B) - Giảm số lượng ở mức 1 -> Số lượng vẫn là 1', () => {
  useCartStore.setState({ items: [{ ...ticketA, lineId: 'line-a', quantity: 1 }] })

  useCartStore.getState().updateQuantity('line-a', -1)

  assert.equal(useCartStore.getState().items[0].quantity, 1)
})

test('UTCID05 (N) - Tăng số lượng -> Cộng amount vào vé cùng lineId', () => {
  useCartStore.setState({ items: [{ ...ticketA, lineId: 'line-a', quantity: 1 }] })

  useCartStore.getState().updateQuantity('line-a', 2)

  assert.equal(useCartStore.getState().items[0].quantity, 3)
})

test('UTCID06 (N) - Xóa giỏ -> Danh sách vé rỗng', () => {
  useCartStore.setState({ items: [{ ...ticketA, lineId: 'line-a', quantity: 1 }] })

  useCartStore.getState().clearCart()

  assert.deepEqual(useCartStore.getState().items, [])
})

test('UTCID07 (N) - Mua một phần số lượng -> Giữ lại số vé chưa mua', () => {
  useCartStore.setState({ items: [{ ...ticketA, lineId: 'line-a', quantity: 4 }] })

  useCartStore.getState().removePurchasedItems([{ ticketTypeId: ticketA.id, quantity: 2 }])

  assert.deepEqual(useCartStore.getState().items, [{ ...ticketA, lineId: 'line-a', quantity: 2 }])
})

test('UTCID08 (N) - Mua hết số lượng trong giỏ -> Loại vé khỏi giỏ', () => {
  useCartStore.setState({
    items: [
      { ...ticketA, lineId: 'line-a', quantity: 2 },
      { ...ticketB, lineId: 'line-b', quantity: 1 },
    ]
  })

  useCartStore.getState().removePurchasedItems([{ ticketTypeId: ticketA.id, quantity: 2 }])

  assert.deepEqual(useCartStore.getState().items, [{ ...ticketB, lineId: 'line-b', quantity: 1 }])
})

test('UTCID09 (N) - toggleCart và closeCart -> Đổi trạng thái mở rồi đóng giỏ', () => {
  const { toggleCart, closeCart } = useCartStore.getState()

  toggleCart()
  assert.equal(useCartStore.getState().isCartOpen, true)
  closeCart()
  assert.equal(useCartStore.getState().isCartOpen, false)
})

test('PF-CAR-01 - Giỏ hàng được khôi phục từ sessionStorage sau khi tải lại module', async () => {
  useCartStore.getState().addToCart({ ...ticketA, quantity: 2 })

  const lineId = useCartStore.getState().items[0].lineId
  const persisted = JSON.parse(storage.get('thanh-minh-cart'))
  assert.deepEqual(persisted.state.items, [{ ...ticketA, lineId, quantity: 2 }])

  const reloaded = await import(`./cartStore.js?reload=${Date.now()}-${Math.random()}`)
  assert.deepEqual(reloaded.useCartStore.getState().items, [{ ...ticketA, lineId, quantity: 2 }])
})

test('PF-CAR-02 - Giới hạn số lượt/vé và số lượng vé tối đa 60', () => {
  const veLuot = { id: 'ticket-luot', name: 'Vé lượt', price: 20000, ticketCategory: 'VE_LUOT' }
  const { addToCart, updateRequestedEntries, updateQuantity } = useCartStore.getState()

  addToCart({ ...veLuot, quantity: 99, requestedEntries: 999 })
  const lineId = useCartStore.getState().items[0].lineId
  assert.equal(useCartStore.getState().items[0].quantity, 60)
  assert.equal(useCartStore.getState().items[0].requestedEntries, 60)

  updateRequestedEntries(lineId, 12121212121212)
  assert.equal(useCartStore.getState().items[0].requestedEntries, 60)

  updateQuantity(lineId, 5)
  assert.equal(useCartStore.getState().items[0].quantity, 60)
})

test('PF-CAR-03 - Khôi phục giỏ hàng cũ trong sessionStorage thiếu lineId tự bù lineId và kẹp về tối đa 60', async () => {
  storage.set('thanh-minh-cart', JSON.stringify({
    state: {
      items: [{ id: 'stale', name: 'Vé test', price: 3000, ticketCategory: 'VE_LUOT', quantity: 999, requestedEntries: 12121212121212 }]
    },
    version: 0,
  }))

  const reloaded = await import(`./cartStore.js?reload-stale=${Date.now()}-${Math.random()}`)
  const item = reloaded.useCartStore.getState().items[0]
  assert.ok(item.lineId)
  assert.equal(item.quantity, 60)
  assert.equal(item.requestedEntries, 60)
})

test('PF-CAR-04 - Vé lượt khác số lượt tách dòng riêng và không ghi đè số lượt dòng cũ', () => {
  const veLuot = { id: 'ticket-luot', name: 'Vé lượt trẻ em', price: 30000, ticketCategory: 'VE_LUOT' }
  const { addToCart } = useCartStore.getState()

  addToCart({ ...veLuot, quantity: 1, requestedEntries: 3 })
  addToCart({ ...veLuot, quantity: 1, requestedEntries: 2 })
  addToCart({ ...veLuot, quantity: 1, requestedEntries: 3 })
  addToCart({ ...veLuot, quantity: 1, requestedEntries: 1 })

  const items = useCartStore.getState().items
  assert.equal(items.length, 3)
  assert.equal(new Set(items.map((i) => i.lineId)).size, 3)
  assert.deepEqual(
    items.map((i) => ({ requestedEntries: i.requestedEntries, quantity: i.quantity })),
    [
      { requestedEntries: 3, quantity: 2 },
      { requestedEntries: 2, quantity: 1 },
      { requestedEntries: 1, quantity: 1 },
    ]
  )
})

test('PF-CAR-05 - removePurchasedItems khớp chính xác customEntries và không trừ trùng', () => {
  const veLuot = { id: 'ticket-luot', name: 'Vé lượt', price: 30000, ticketCategory: 'VE_LUOT' }
  useCartStore.setState({
    items: [
      { ...veLuot, lineId: 'l1', quantity: 1, requestedEntries: 3 },
      { ...veLuot, lineId: 'l2', quantity: 1, requestedEntries: 3 },
      { ...veLuot, lineId: 'l3', quantity: 1, requestedEntries: 2 },
    ]
  })

  useCartStore.getState().removePurchasedItems([{ ticketTypeId: 'ticket-luot', quantity: 1, customEntries: 3 }])

  assert.deepEqual(
    useCartStore.getState().items.map((i) => i.lineId),
    ['l2', 'l3']
  )
})
