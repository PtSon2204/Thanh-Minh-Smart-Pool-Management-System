import { Outlet } from 'react-router-dom'
import Navbar from '../components/shared/Navbar'
import Footer from '../components/shared/Footer'
import CartDrawer from '../features/cart/components/CartDrawer'
import FloatingContact from '../components/shared/FloatingContact'
import GlobalSafetyAlertsHost from '../features/safety/components/GlobalSafetyAlertsHost'
import { useAuthStore } from '../features/auth/store/authStore'
import { hasSessionRole } from '../features/auth/utils/sessionRoles'
import './MainLayout.css'

export default function MainLayout() {
  const session = useAuthStore((state) => state.session)
  const isCustomer = hasSessionRole(session, 'CUSTOMER')

  return (
    <div className="main-layout">
      <Navbar />
      <div className="main-content">
        <Outlet />
      </div>
      <FloatingContact />
      {isCustomer && <CartDrawer />}
      <Footer />
      <GlobalSafetyAlertsHost />
    </div>
  )
}

