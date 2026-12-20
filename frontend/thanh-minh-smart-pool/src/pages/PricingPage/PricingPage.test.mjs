import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import vm from 'node:vm'
import { transformWithOxc } from 'vite'
import { canPurchaseOnlineTickets } from '../../features/auth/utils/sessionRoles.js'

const sampleTickets = [
  { id: 't1', name: 'Vé lượt (người lớn)', price: 35000, ticketCategory: 'VE_LUOT' },
  { id: 't2', name: 'Vé tháng (người lớn)', price: 550000, ticketCategory: 'VE_THANG', durationDays: 30 },
]

async function renderPricingPage(session, liveStatus = { operationalStatus: 'Open', currentSwimmers: 10, maxCapacity: 100 }) {
  const added = []
  const navigated = []
  const slots = []
  const errors = []
  let maintenanceModalCalls = 0
  let cursor = 0
  const element = (type, props, ...children) => ({ type, key: props?.key, props: { ...props, children } })

  const context = {
    React: { createElement: element, Fragment: 'Fragment' },
    canPurchaseOnlineTickets,
    useState: (initial) => {
      const idx = cursor++
      if (!(idx in slots)) slots[idx] = typeof initial === 'function' ? initial() : initial
      return [slots[idx], (next) => { slots[idx] = typeof next === 'function' ? next(slots[idx]) : next }]
    },
    useMemo: (factory) => factory(),
    useNavigate: () => (to) => navigated.push(to),
    useLocation: () => ({ pathname: '/bang-gia' }),
    useAuthStore: () => ({ session }),
    useCartStore: (selector) => selector({ addToCart: (item) => added.push(item) }),
    useQuery: ({ queryKey }) => {
      if (queryKey[0] === 'ticket-types-public') {
        return { data: sampleTickets, isLoading: false, isError: false, refetch: () => {} }
      }
      return { data: liveStatus }
    },
    message: { success: () => {}, error: (msg) => errors.push(msg) },
    Modal: { confirm: () => {}, warning: () => {} },
    showPoolMaintenanceModal: () => { maintenanceModalCalls += 1 },
    ExclamationCircleOutlined: 'ExclamationCircleOutlined',
    poolAccessService: { getLiveStatus: async () => ({}) },
    apiClient: { get: async () => ({ data: [] }) },
  }

  const source = readFileSync(new URL('./PricingPage.jsx', import.meta.url), 'utf8')
    .replace(/^import[^\n]*\r?\n/gm, '')
    .replace('export default function ', 'function ')
  const compiled = await transformWithOxc(source, 'PricingPage.jsx', { jsx: { runtime: 'classic' } })
  vm.createContext(context)
  vm.runInContext(compiled.code, context)

  const tree = context.PricingPage()

  function collect(node) {
    if (!node || typeof node !== 'object') return []
    if (Array.isArray(node)) return node.flatMap(collect)
    return [node, ...collect(node.props?.children)]
  }

  function textOf(node) {
    if (typeof node === 'string' || typeof node === 'number') return String(node)
    if (!node || typeof node !== 'object') return ''
    if (Array.isArray(node)) return node.map(textOf).join('')
    return textOf(node.props?.children)
  }

  const nodes = collect(tree)
  const addButtons = nodes.filter((n) => n.type === 'button' && n.props?.className === 'pl-btn-add-cart')
  const entryInputs = nodes.filter((n) => n.type === 'input' && n.props?.type === 'number')
  const cardNames = nodes.filter((n) => n.type === 'h2' && n.props?.className === 'pl-ticket-name').map(textOf)

  return { addButtons, entryInputs, cardNames, added, navigated, errors, getMaintenanceModalCalls: () => maintenanceModalCalls }
}

test('PricingPage hides add-to-cart buttons and entry selectors for staff roles while keeping ticket info', async () => {
  for (const role of ['SALES', 'LIFEGUARD', 'ADMIN', 'COACH']) {
    const view = await renderPricingPage({ id: 'u1', role, roles: [role] })
    assert.deepEqual(view.cardNames, ['Vé lượt (người lớn)', 'Vé tháng (người lớn)'])
    assert.equal(view.addButtons.length, 0, `${role} must not see add-to-cart button`)
    assert.equal(view.entryInputs.length, 0, `${role} must not see entry quantity input`)
  }
})

test('PricingPage shows add-to-cart buttons without inline entry selectors for guests and customers', async () => {
  const guestView = await renderPricingPage(null)
  assert.equal(guestView.addButtons.length, 2)
  assert.equal(guestView.entryInputs.length, 0)
  guestView.addButtons[0].props.onClick()
  assert.deepEqual(guestView.navigated, ['/dang-nhap?redirect=%2Fbang-gia'])

  const customerView = await renderPricingPage({ id: 'c1', role: 'CUSTOMER', roles: ['CUSTOMER'] })
  assert.equal(customerView.addButtons.length, 2)
  assert.equal(customerView.entryInputs.length, 0)
  customerView.addButtons[0].props.onClick()
  assert.equal(customerView.added.length, 1)
})

test('PricingPage opens maintenance popup instead of leaking statusReason toast when pool is paused', async () => {
  const view = await renderPricingPage(
    { id: 'c1', role: 'CUSTOMER', roles: ['CUSTOMER'] },
    { operationalStatus: 'Maintenance', statusReason: 'Phao cứu sinh #2 gặp sự cố', currentSwimmers: 0, maxCapacity: 100 }
  )
  view.addButtons[0].props.onClick()
  assert.equal(view.getMaintenanceModalCalls(), 1)
  assert.equal(view.errors.length, 0)
  assert.equal(view.added.length, 0)
})
