import { useState, useEffect } from 'react'
import { Link, useLocation, useNavigate } from 'react-router-dom'
import { Avatar, Badge, Button, Drawer, Dropdown, message, Popover, Spin, Typography } from 'antd'
import { BellOutlined, CheckOutlined, UserOutlined, LogoutOutlined, LockOutlined, CalendarOutlined, SafetyCertificateOutlined, TeamOutlined, DashboardOutlined, IdcardOutlined, HistoryOutlined, ShoppingOutlined } from '@ant-design/icons'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import './Navbar.css'
import logoImg from '../../assets/logo-be-boi-thanh-minh.png'
import VoltageButton from './VoltageButton'
import { useAuthStore } from '../../features/auth/store/authStore'
import CartIcon from '../../features/cart/components/CartIcon'
import profileService from '../../features/profiles/services/profileService'
import authService from '../../features/auth/services/authService'
import { getDashboardNav, getSessionRoles } from '../../features/auth/utils/sessionRoles'
import ticketService from '../../features/tickets/services/ticketService'
import { notificationService } from '../../features/notifications/services/notificationService'

function MyNotificationBell({ userId }) {
  const cache = useQueryClient()
  const query = useQuery({
    queryKey: ['my-notifications', userId],
    queryFn: () => notificationService.getMine({ page: 1, pageSize: 8 }),
    enabled: Boolean(userId),
    refetchInterval: 60000,
    retry: false,
  })
  const markRead = useMutation({
    mutationFn: notificationService.markMineAsRead,
    retry: false,
    onSuccess: () => cache.invalidateQueries({ queryKey: ['my-notifications', userId] }),
    onError: () => message.error('Không thể cập nhật trạng thái thông báo.'),
  })
  const content = query.isLoading ? <Spin size="small" aria-label="Đang tải thông báo" /> : (
    <div className="navbar-notification-list" role="list">
      {(query.data?.items || []).length === 0 && <Typography.Text type="secondary">Chưa có thông báo.</Typography.Text>}
      {(query.data?.items || []).map((item) => <div className="navbar-notification-item" key={item.id} role="listitem">
        <div><Typography.Text strong={!item.isRead}>{item.title}</Typography.Text><Typography.Paragraph type="secondary">{item.content}</Typography.Paragraph></div>
        {!item.isRead && <Button type="link" size="small" icon={<CheckOutlined />} disabled={markRead.isPending} onClick={() => markRead.mutate(item.id)}>Đã đọc</Button>}
      </div>)}
    </div>
  )
  return <Popover title="Thông báo của tôi" content={<div className="navbar-notifications">{query.isError ? <Button type="link" onClick={() => query.refetch()}>Không tải được. Thử lại</Button> : content}</div>} trigger="click" placement="bottomRight">
    <Button type="text" aria-label={`Thông báo của tôi, ${query.data?.unreadCount || 0} chưa đọc`} icon={<Badge count={query.data?.unreadCount || 0} size="small"><BellOutlined /></Badge>} />
  </Popover>
}

const navItems = [
  { label: 'Trang chủ', to: '/' },
  { label: 'Giới thiệu', to: '/gioi-thieu' },
  { label: 'Bảng giá vé', to: '/bang-gia' },
  { label: 'Liên hệ', to: '/lien-he' },
]

export default function Navbar() {
  const [scrolled, setScrolled] = useState(false)
  const [menuOpen, setMenuOpen] = useState(false)
  
  const location = useLocation()
  const navigate = useNavigate()

  const { session } = useAuthStore()
  const roles = getSessionRoles(session)
  const isCustomer = roles.includes('CUSTOMER')
  const isCoach = roles.includes('COACH')
  const dashboardNav = getDashboardNav(session)
  const staffDashboardNav = !isCoach ? dashboardNav : null
  const { data: orderSummary } = useQuery({
    queryKey: ['myOrderSummary', session?.id],
    queryFn: ({ signal }) => ticketService.getMyOrdersSummary(signal),
    enabled: Boolean(session?.id && isCustomer),
    refetchInterval: (query) => (query.state.data?.unpaidCount ?? 0) > 0 ? 15000 : false,
    refetchOnWindowFocus: true,
  })
  const visibleNavItems = isCustomer
    ? [...navItems, { label: 'Đơn hàng', to: '/don-hang', badgeCount: orderSummary?.unpaidCount ?? 0 }, { label: 'Lớp học bơi', to: '/lop-hoc' }]
    : !session ? [...navItems, { label: 'Lớp học bơi', to: '/lop-hoc' }] : navItems

  async function handleLogout() {
    try {
      await authService.logout()
    } catch {
      message.warning('Không thể xác nhận đăng xuất với máy chủ. Phiên trên thiết bị đã được xóa.')
    }
    navigate('/dang-nhap', { replace: true })
  }
  const { data: profileData } = useQuery({
    queryKey: ['myProfile', session?.id],
    queryFn: profileService.getMyProfile,
    enabled: Boolean(session?.id)
  })

  useEffect(() => {
    const handleScroll = () => setScrolled(window.scrollY > 50)
    window.addEventListener('scroll', handleScroll)
    return () => window.removeEventListener('scroll', handleScroll)
  }, [])

  useEffect(() => {
    // eslint-disable-next-line react-hooks/set-state-in-effect
    setMenuOpen(false)
  }, [location])

  useEffect(() => {
    const desktop = window.matchMedia('(min-width: 1025px)')
    const closeMenu = () => setMenuOpen(false)
    desktop.addEventListener('change', closeMenu)
    return () => desktop.removeEventListener('change', closeMenu)
  }, [])

  const userMenu = {
    items: [
      isCustomer && {
        key: 'orders',
        icon: <ShoppingOutlined />,
        label: orderSummary?.unpaidCount > 0
          ? <Badge count={orderSummary.unpaidCount} overflowCount={99}>Đơn hàng</Badge>
          : 'Đơn hàng',
        onClick: () => navigate('/don-hang')
      },
      isCustomer && {
        key: '0',
        icon: <UserOutlined />,
        label: 'Thẻ của tôi',
        onClick: () => navigate('/the-cua-toi')
      },
      isCustomer && {
        key: 'my-classes',
        icon: <CalendarOutlined />,
        label: 'Lớp học của tôi',
        onClick: () => navigate('/lop-hoc-cua-toi')
      },
      isCustomer && {
        key: 'become-coach',
        icon: <SafetyCertificateOutlined />,
        label: 'Yêu cầu Coach',
        onClick: () => navigate('/tro-thanh-coach')
      },
      isCoach && {
        key: 'classes',
        icon: <TeamOutlined />,
        label: 'Quản lý lớp dạy',
        onClick: () => navigate('/coach/classes')
      },
      staffDashboardNav && {
        key: 'dashboard',
        icon: <DashboardOutlined />,
        label: staffDashboardNav.label,
        onClick: () => navigate(staffDashboardNav.path)
      },
      {
        key: '1',
        icon: <IdcardOutlined />,
        label: 'Hồ sơ cá nhân',
        onClick: () => navigate('/ho-so')
      },
      {
        key: '2',
        icon: <LockOutlined />,
        label: 'Đổi mật khẩu',
        onClick: () => navigate('/doi-mat-khau')
      },
      isCustomer && { key: '3', icon: <HistoryOutlined />, label: 'Lịch sử vào bể', onClick: () => navigate('/lich-su-vao-be') },
      {
        key: '4',
        icon: <LogoutOutlined />,
        label: 'Đăng xuất',
        danger: true,
        onClick: () => { void handleLogout() }
      }
    ].filter(Boolean)
  }

  return (
    <nav className={`navbar${scrolled ? ' navbar-scrolled' : ''}`}>
      {/* Main bar */}
      <div className="navbar-main">
        <div className="container">
          <Link to="/" className="navbar-logo" aria-label="Trang chủ Bể bơi Thanh Minh">
            <img src={logoImg} alt="Logo Bể bơi Thanh Minh" className="navbar-logo-img" />
          </Link>

          <ul className="navbar-nav">
            {visibleNavItems.map((item) => (
              <li key={item.to} className="nav-item">
                <Link
                  to={item.to}
                  className={`nav-link${location.pathname === item.to ? ' active' : ''}`}
                >
                  {item.badgeCount > 0
                    ? <Badge count={item.badgeCount} overflowCount={99} offset={[8, -2]}>{item.label}</Badge>
                    : item.label}
                  {item.children && <span style={{ fontSize: '0.65rem' }}>▼</span>}
                </Link>
                {item.children && (
                  <div className="nav-dropdown">
                    {item.children.map((child) => (
                      <Link key={child.to} to={child.to}>
                        {child.label}
                      </Link>
                    ))}
                  </div>
                )}
              </li>
            ))}
          </ul>

          <div className="navbar-cta">
            {session ? (
              <>
                {dashboardNav && !isCustomer && (
                  <Link to={dashboardNav.path} className="navbar-dashboard-link">
                    <DashboardOutlined />
                    <span>{dashboardNav.label}</span>
                  </Link>
                )}
                {isCustomer && <CartIcon />}
                <MyNotificationBell userId={session.id} />
                <div style={{ marginLeft: '12px', display: 'flex', alignItems: 'center', gap: '8px' }}>
                  <Dropdown menu={userMenu} placement="bottomRight" trigger={['click']}>
                    <div style={{ display: 'flex', alignItems: 'center', gap: '8px', cursor: 'pointer', padding: '4px 8px', borderRadius: '24px', background: 'transparent', transition: 'background 0.2s' }} className="user-dropdown-trigger">
                      <Avatar src={profileData?.avatarUrl} style={{ backgroundColor: '#f97316' }} icon={<UserOutlined />} />
                      <span style={{ fontWeight: 600, color: '#002c8c' }}>{profileData?.fullName || session.username}</span>
                    </div>
                  </Dropdown>
                </div>
              </>
            ) : (
              <>
                <VoltageButton to="/dang-ky" variant="outline">
                  Đăng ký
                </VoltageButton>
                <VoltageButton to="/dang-nhap" variant="solid">
                  Đăng nhập
                </VoltageButton>
              </>
            )}
          </div>

          <div className="navbar-mobile-actions">
            {isCustomer && <CartIcon />}
            {session && <MyNotificationBell userId={session.id} />}
            <button
              className="hamburger"
              onClick={() => setMenuOpen(!menuOpen)}
              aria-label="Mở menu điều hướng"
              aria-expanded={menuOpen}
              aria-controls="mobile-navigation"
            >
              <span />
              <span />
              <span />
            </button>
          </div>
        </div>
      </div>
      <Drawer
        title="Thanh Minh Smart Pool"
        placement="right"
        open={menuOpen}
        onClose={() => setMenuOpen(false)}
        width={320}
        rootClassName="mobile-navigation-drawer"
      >
        <div id="mobile-navigation" className="mobile-navigation">
          {visibleNavItems.map(item => <Link key={item.to} to={item.to} aria-current={location.pathname === item.to ? 'page' : undefined} onClick={() => setMenuOpen(false)}>{item.badgeCount > 0 ? <Badge count={item.badgeCount} overflowCount={99}>{item.label}</Badge> : item.label}</Link>)}
          <div className="mobile-navigation-account">
            {session ? <>
              <strong>{profileData?.fullName || session.username}</strong>
              {dashboardNav && <Link to={dashboardNav.path} onClick={() => setMenuOpen(false)}>{dashboardNav.label}</Link>}
              {userMenu.items.map(item => <button key={item.key} type="button" onClick={() => { setMenuOpen(false); item.onClick() }}>{item.icon}{item.label}</button>)}
            </> : <>
              <Link to="/dang-ky" onClick={() => setMenuOpen(false)}>Đăng ký</Link>
              <Link to="/dang-nhap" onClick={() => setMenuOpen(false)}>Đăng nhập</Link>
            </>}
          </div>
        </div>
      </Drawer>
    </nav>
  )
}


