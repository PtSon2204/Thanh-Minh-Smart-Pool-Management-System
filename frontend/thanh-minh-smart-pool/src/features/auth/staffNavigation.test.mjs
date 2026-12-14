import test from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import vm from 'node:vm'
import { transformWithOxc } from 'vite'
import { getDashboardNav, getSessionRoles, hasSessionRole } from '../auth/utils/sessionRoles.js'

function stripImports(source) {
  return source
    .replace(/^import\s+[\s\S]*?from\s+['"][^'"]+['"];?\r?\n/gm, '')
    .replace(/^import\s+['"][^'"]+['"];?\r?\n/gm, '')
}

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

async function renderChangePasswordPage({ pathname, session }) {
  const element = (type, props, ...children) => ({ type, key: props?.key, props: { ...props, children } })
  const context = {
    React: { createElement: element, Fragment: 'Fragment' },
    getDashboardNav,
    useState: (initial) => [typeof initial === 'function' ? initial() : initial, () => {}],
    useLocation: () => ({ pathname }),
    useNavigate: () => () => {},
    useAuthStore: (selector) => selector({ session }),
    useForm: () => ({ register: () => ({}), handleSubmit: (fn) => fn, formState: { errors: {} } }),
    zodResolver: () => () => ({}),
    changePasswordFormSchema: {},
    authService: {},
    Link: 'Link',
    ArrowLeft: 'ArrowLeft',
    ArrowRight: 'ArrowRight',
    Eye: 'Eye',
    EyeOff: 'EyeOff',
    KeyRound: 'KeyRound',
    LockKeyhole: 'LockKeyhole',
    ShieldCheck: 'ShieldCheck',
  }

  const source = stripImports(readFileSync(new URL('../../pages/ChangePasswordPage/ChangePasswordPage.jsx', import.meta.url), 'utf8'))
    .replace('export default function ', 'function ')
  const compiled = await transformWithOxc(source, 'ChangePasswordPage.jsx', { jsx: { runtime: 'classic' } })
  vm.createContext(context)
  vm.runInContext(compiled.code, context)

  const links = collect(context.ChangePasswordPage()).filter((n) => n.type === 'Link')
  return links.map((l) => ({ to: l.props.to, text: textOf(l), className: l.props.className }))
}

async function renderProfilePage({ session }) {
  const element = (type, props, ...children) => ({ type, key: props?.key, props: { ...props, children } })
  let stateIndex = 0
  const states = [false, false, false, { fullName: 'Nguyễn Thị Sơn', email: 'son@example.com' }]
  const context = {
    React: { createElement: element, Fragment: 'Fragment' },
    getDashboardNav,
    hasSessionRole,
    useState: () => [states[stateIndex++], () => {}],
    useCallback: (fn) => fn,
    useEffect: () => {},
    useQueryClient: () => ({ invalidateQueries: () => {} }),
    useAuthStore: (selector) => selector({ session }),
    Form: Object.assign('Form', { useForm: () => [{}], Item: 'FormItem' }),
    Button: 'Button',
    Input: 'Input',
    DatePicker: 'DatePicker',
    Avatar: 'Avatar',
    Spin: 'Spin',
    Upload: 'Upload',
    Link: 'Link',
    Mail: 'Mail',
    Phone: 'Phone',
    Camera: 'Camera',
    ArrowLeft: 'ArrowLeft',
    UserOutlined: 'UserOutlined',
    AccountRentalHistory: 'AccountRentalHistory',
    dayjs: () => ({}),
    profileService: {},
    message: { error: () => {}, success: () => {} },
  }

  const source = stripImports(readFileSync(new URL('../../pages/ProfilePage/ProfilePage.jsx', import.meta.url), 'utf8'))
    .replace('export default ProfilePage;', 'this.ProfilePage = ProfilePage;')
  const compiled = await transformWithOxc(source, 'ProfilePage.jsx', { jsx: { runtime: 'classic' } })
  vm.createContext(context)
  vm.runInContext(compiled.code, context)

  const links = collect(context.ProfilePage()).filter((n) => n.type === 'Link')
  return links.map((l) => ({ to: l.props.to, text: textOf(l), className: l.props.className }))
}

async function renderNavbar({ session, pathname = '/ho-so' }) {
  const navigated = []
  const element = (type, props, ...children) => ({ type, key: props?.key, props: { ...props, children } })
  const context = {
    React: { createElement: element, Fragment: 'Fragment' },
    getDashboardNav,
    getSessionRoles,
    useState: (initial) => [typeof initial === 'function' ? initial() : initial, () => {}],
    useEffect: () => {},
    useLocation: () => ({ pathname }),
    useNavigate: () => (to) => navigated.push(to),
    useAuthStore: () => ({ session }),
    useQuery: () => ({ data: { fullName: 'Nguyễn Thị Sơn' } }),
    useQueryClient: () => ({}),
    useMutation: () => ({ mutate: () => {}, isPending: false }),
    Link: 'Link',
    Avatar: 'Avatar',
    Badge: 'Badge',
    Button: 'Button',
    Drawer: 'Drawer',
    Dropdown: 'Dropdown',
    Popover: 'Popover',
    Spin: 'Spin',
    Typography: { Text: 'Text', Paragraph: 'Paragraph' },
    message: { warning: () => {}, error: () => {} },
    logoImg: 'logo.png',
    VoltageButton: 'VoltageButton',
    CartIcon: 'CartIcon',
    profileService: { getMyProfile: async () => ({}) },
    authService: { logout: async () => {} },
    ticketService: { getMyOrdersSummary: async () => ({}) },
    notificationService: { getMine: async () => ({ items: [], unreadCount: 0 }), markMineAsRead: async () => {} },
    BellOutlined: 'BellOutlined',
    CheckOutlined: 'CheckOutlined',
    UserOutlined: 'UserOutlined',
    LogoutOutlined: 'LogoutOutlined',
    LockOutlined: 'LockOutlined',
    CalendarOutlined: 'CalendarOutlined',
    SafetyCertificateOutlined: 'SafetyCertificateOutlined',
    TeamOutlined: 'TeamOutlined',
    DashboardOutlined: 'DashboardOutlined',
    IdcardOutlined: 'IdcardOutlined',
    HistoryOutlined: 'HistoryOutlined',
    ShoppingOutlined: 'ShoppingOutlined',
  }

  const source = stripImports(readFileSync(new URL('../../components/shared/Navbar.jsx', import.meta.url), 'utf8'))
    .replace('export default function ', 'function ')
  const compiled = await transformWithOxc(source, 'Navbar.jsx', { jsx: { runtime: 'classic' } })
  vm.createContext(context)
  vm.runInContext(compiled.code, context)

  const nodes = collect(context.Navbar())
  const links = nodes.filter((n) => n.type === 'Link').map((l) => ({ to: l.props.to, text: textOf(l), className: l.props.className }))
  const dropdownNode = nodes.find((n) => n.type === 'Dropdown')
  return { links, dropdownMenu: dropdownNode?.props?.menu, navigated }
}

test('ChangePasswordPage links back to role-specific dashboard on /admin/doi-mat-khau and offers dashboard shortcut on /doi-mat-khau', async () => {
  const salesAdminRoute = await renderChangePasswordPage({
    pathname: '/admin/doi-mat-khau',
    session: { id: 's1', role: 'SALES', roles: ['SALES'] },
  })
  assert.deepEqual(
    salesAdminRoute.map((l) => l.to),
    ['/admin/tickets/pos', '/admin/tickets/pos'],
  )

  const lifeguardAdminRoute = await renderChangePasswordPage({
    pathname: '/admin/doi-mat-khau',
    session: { id: 'l1', role: 'LIFEGUARD', roles: ['LIFEGUARD'] },
  })
  assert.deepEqual(
    lifeguardAdminRoute.map((l) => l.to),
    ['/admin/staff/schedule', '/admin/staff/schedule'],
  )

  const salesPublicRoute = await renderChangePasswordPage({
    pathname: '/doi-mat-khau',
    session: { id: 's1', role: 'SALES', roles: ['SALES'] },
  })
  assert.deepEqual(
    salesPublicRoute.map((l) => l.to),
    ['/ho-so', '/admin/tickets/pos', '/ho-so'],
  )

  const restrictedRoute = await renderChangePasswordPage({
    pathname: '/doi-mat-khau',
    session: { id: 's1', role: 'SALES', roles: ['SALES'], mustChangePassword: true },
  })
  assert.deepEqual(
    restrictedRoute.map((l) => l.to),
    ['/ho-so', '/ho-so'],
  )
})

test('ProfilePage shows dashboard back link for staff and hides it for customers', async () => {
  const salesLinks = await renderProfilePage({ session: { id: 's1', role: 'SALES', roles: ['SALES'] } })
  assert.equal(salesLinks.length, 1)
  assert.equal(salesLinks[0].to, '/admin/tickets/pos')
  assert.match(salesLinks[0].text, /Quay lại bảng điều khiển bán vé/)

  const customerLinks = await renderProfilePage({ session: { id: 'c1', role: 'CUSTOMER', roles: ['CUSTOMER'] } })
  assert.equal(customerLinks.length, 0)
})

test('Navbar exposes dashboard navigation in header, dropdown, and drawer for SALES without broken /admin links', async () => {
  const salesNav = await renderNavbar({ session: { id: 's1', role: 'SALES', roles: ['SALES'], username: 'seller' } })
  const headerLink = salesNav.links.find((l) => l.className === 'navbar-dashboard-link')
  assert.equal(headerLink?.to, '/admin/tickets/pos')
  assert.equal(salesNav.links.some((l) => l.to === '/admin'), false)

  const dashboardItem = salesNav.dropdownMenu.items.find((item) => item.key === 'dashboard')
  assert.equal(dashboardItem?.label, 'Bảng điều khiển bán vé')
  dashboardItem.onClick()
  assert.deepEqual(salesNav.navigated, ['/admin/tickets/pos'])
})
