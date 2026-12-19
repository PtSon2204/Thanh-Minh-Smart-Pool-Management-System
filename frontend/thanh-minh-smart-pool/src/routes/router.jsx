import { createBrowserRouter, Navigate, Outlet, useLocation } from "react-router-dom";
import { hasValidAccessToken, useAuthStore } from "../features/auth/store/authStore";
import MainLayout from "../layouts/MainLayout";
import HomePage from "../pages/HomePage/HomePage";
import AboutPage from "../pages/AboutPage/AboutPage";
import PricingPage from "../pages/PricingPage/PricingPage";
import ContactPage from "../pages/ContactPage/ContactPage";
import NotFoundPage from "../pages/NotFoundPage/NotFoundPage";
import AuthPage from "../pages/AuthPage/AuthPage";
import ChangePasswordPage from "../pages/ChangePasswordPage/ChangePasswordPage";
import ProfilePage from "../pages/ProfilePage/ProfilePage";
import MyCardPage from "../pages/MyCardPage/MyCardPage";
import MyOrdersPage from "../pages/MyOrdersPage/MyOrdersPage";
import PaymentHistoryPage from "../pages/PaymentHistoryPage/PaymentHistoryPage";
import PoolEntryHistoryPage from "../pages/PoolEntryHistoryPage/PoolEntryHistoryPage";
import Error401Page from "../pages/Error401Page/Error401Page";
import ProtectedRoute from "./ProtectedRoute";
import AdminLayout from "../layouts/admin/AdminLayout";
import DashboardPage from "../pages/admin/dashboard/DashboardPage";
import OfflineSalesPage from "../pages/admin/tickets/OfflineSalesPage";
import DailySalesPage from "../pages/admin/tickets/DailySalesPage";
import TicketTypePage from "../pages/admin/tickets/TicketTypePage";
import ServicePage from "../pages/admin/services/ServicePage";
import RentalPage from "../pages/admin/rentals/RentalPage";
import VoucherPage from "../pages/admin/vouchers/VoucherPage";
import CustomerStatisticsPage from "../pages/admin/statistics/CustomerStatisticsPage";
import TicketRevenueStatisticsPage from "../pages/admin/statistics/TicketRevenueStatisticsPage";
import MonthlyTicketsPage from "../pages/admin/statistics/MonthlyTicketsPage";
import IncidentStatisticsPage from "../pages/admin/statistics/IncidentStatisticsPage";
import RevenueStatisticsPage from "../pages/admin/statistics/RevenueStatisticsPage";
import RentalStatisticsPage from "../pages/admin/statistics/RentalStatisticsPage";
import StaffProfilesPage from "../pages/admin/staff/StaffProfilesPage";
import StaffLeaveRequestsPage from "../pages/admin/staff/StaffLeaveRequestsPage";
import ShiftManagementPage from "../pages/admin/staff/ShiftManagementPage";
import StaffSchedulePage from "../pages/admin/staff/StaffSchedulePage";
import OperationalTasksPage from "../pages/admin/staff/OperationalTasksPage";
import StaffAttendancePage from "../pages/admin/staff/StaffAttendancePage";
import StaffQrAttendancePage from "../pages/admin/staff/StaffQrAttendancePage";
import StaffAttendanceScanPage from "../pages/admin/staff/StaffAttendanceScanPage";
import TicketScannerPage from "../pages/admin/tickets/TicketScannerPage";
import UserManagementPage from "../pages/admin/users/UserManagementPage";
import RolePermissionsPage from "../pages/admin/permissions/RolePermissionsPage";
import EquipmentPage from "../pages/admin/equipments/EquipmentPage";
import DailyInspectionPage from "../pages/admin/equipments/DailyInspectionPage";
import DailyInspectionHistoryPage from "../pages/admin/equipments/DailyInspectionHistoryPage";
import PoolOperationsPage from "../pages/admin/equipments/PoolOperationsPage";
import InvoicePrintPage from "../pages/admin/payments/InvoicePrintPage";
import WaitingInvoicesPage from "../pages/admin/payments/WaitingInvoicesPage";
import ActivateAlertPage from "../pages/admin/safety/ActivateAlertPage";
import IncidentHistoryPage from "../pages/admin/safety/IncidentHistoryPage";
import CameraListPage from "../pages/admin/safety/CameraListPage";
import MonitoringAlertsPage from "../pages/admin/safety/MonitoringAlertsPage";
import ThresholdsPage from "../pages/admin/safety/ThresholdsPage";
import CreateSwimClassPage from "../pages/coach/classes/CreateSwimClassPage";
import SwimClassListPage from "../pages/coach/classes/SwimClassListPage";
import SwimClassCatalogPage from "../pages/classes/SwimClassCatalogPage";
import SwimClassDetailPage from "../pages/coach/classes/SwimClassDetailPage";
import SwimClassStudentsPage from "../pages/coach/classes/SwimClassStudentsPage";
import SwimClassCatalogDetailPage from "../pages/classes/SwimClassCatalogDetailPage";
import MySwimClassesPage from "../pages/classes/MySwimClassesPage";
import MyClassAttendancesPage from "../pages/classes/MyClassAttendancesPage";
import CoachSessionAttendancesPage from "../pages/coach/classes/CoachSessionAttendancesPage";
import CoachApplicationPage from "../pages/coachApplications/CoachApplicationPage";
import CoachApplicationsPage from "../pages/admin/coachApplications/CoachApplicationsPage";
import CoachListPage from "../pages/admin/coaches/CoachListPage";
import WaterQualityPage from "../pages/admin/waterQuality/WaterQualityPage";
import NotificationPage from "../pages/admin/notifications/NotificationPage";

// This boundary belongs to the router configuration, not a refreshable component module.
// eslint-disable-next-line react-refresh/only-export-components
function SessionBoundary() {
  const session = useAuthStore((state) => state.session);
  const location = useLocation();
  if (session?.mustChangePassword) {
    if (!hasValidAccessToken(session)) return <Navigate to="/dang-nhap" replace />;
    if (location.pathname !== "/doi-mat-khau")
      return <Navigate to="/doi-mat-khau" replace />;
    return <ChangePasswordPage />;
  }
  return <Outlet />;
}

const router = createBrowserRouter([{ element: <SessionBoundary />, children: [
  {
    element: <MainLayout />,
    children: [
      { path: "/", element: <HomePage /> },
      { path: "/gioi-thieu", element: <AboutPage /> },
      { path: "/bang-gia", element: <PricingPage /> },
      { path: "/lien-he", element: <ContactPage /> },
      { path: "/lop-hoc", element: <SwimClassCatalogPage /> },
      { path: "/lop-hoc/:classId", element: <SwimClassCatalogDetailPage /> },
      {
        element: (
          <ProtectedRoute
            redirectTo="/dang-nhap"
            allowedRoles={["CUSTOMER", "ADMIN", "LIFEGUARD", "SALES", "COACH"]}
          />
        ),
        children: [
          { path: "/ho-so", element: <ProfilePage /> },
          { path: "/doi-mat-khau", element: <ChangePasswordPage /> },
          { path: "/the-cua-toi", element: <MyCardPage /> },
          { path: "/lich-su-vao-be", element: <PoolEntryHistoryPage /> },
        ],
      },
      {
        element: (
          <ProtectedRoute redirectTo="/dang-nhap" allowedRoles={["CUSTOMER"]} />
        ),
        children: [
          { path: "/don-hang", element: <MyOrdersPage /> },
          { path: "/lop-hoc-cua-toi", element: <MySwimClassesPage /> },
          { path: "/lop-hoc-cua-toi/:classId/diem-danh", element: <MyClassAttendancesPage /> },
          { path: "/tro-thanh-coach", element: <CoachApplicationPage /> },
        ],
      },
      {
        element: (
          <ProtectedRoute
            redirectTo="/dang-nhap"
            forbiddenRedirectTo="/tro-thanh-coach"
            allowedRoles={["COACH"]}
          />
        ),
        children: [
          { path: "/coach/classes", element: <SwimClassListPage /> },
          { path: "/coach/classes/create", element: <CreateSwimClassPage /> },
          { path: "/coach/classes/:classId/students", element: <SwimClassStudentsPage /> },
          { path: "/coach/classes/:classId/sessions/:sessionId/attendances", element: <CoachSessionAttendancesPage /> },
          { path: "/coach/classes/:classId", element: <SwimClassDetailPage /> },
        ],
      },
      { path: "*", element: <NotFoundPage /> },
    ],
  },
  { path: "/401", element: <Error401Page /> },
  { path: "/unauthorized", element: <Error401Page /> },
  { path: "/dang-nhap", element: <AuthPage /> },
  { path: "/dang-ky", element: <AuthPage /> },
  { path: "/quen-mat-khau", element: <AuthPage /> },
  { path: "/xac-nhan-otp/dang-ky", element: <AuthPage /> },
  { path: "/xac-nhan-otp/quen-mat-khau", element: <AuthPage /> },
  { path: "/dat-lai-mat-khau", element: <AuthPage /> },

  // Trang in hóa đơn điện tử – standalone, không bọc trong AdminLayout
  {
    element: <ProtectedRoute allowedRoles={["ADMIN", "SALES"]} />,
    children: [
      {
        path: "/admin/payments/invoices/:id/print",
        element: <InvoicePrintPage />,
      },
    ],
  },

  {
    element: (
      <ProtectedRoute allowedRoles={["ADMIN", "LIFEGUARD", "SALES"]} />
    ),
    children: [
      {
        path: "/admin",
        element: <AdminLayout />,
        children: [
          { path: "doi-mat-khau", element: <ChangePasswordPage /> },
          { path: "staff/schedule", element: <StaffSchedulePage /> },
          {
            element: <ProtectedRoute allowedRoles={["ADMIN", "LIFEGUARD"]} />,
            children: [
              { path: "staff/tasks", element: <OperationalTasksPage /> },
            ],
          },
          {
            element: <ProtectedRoute allowedRoles={["ADMIN"]} />,
            children: [
              { index: true, element: <DashboardPage /> },
              {
                path: "equipments/list-equipments",
                element: <EquipmentPage />,
              },
              {
                path: "equipments/inspection-history",
                element: <DailyInspectionHistoryPage />,
              },
              {
                path: "equipments/operations",
                element: <PoolOperationsPage />,
              },
              {
                path: "pool-operations",
                element: (
                  <Navigate to="/admin/equipments/operations" replace />
                ),
              },
              {
                path: "equipment",
                element: (
                  <Navigate to="/admin/equipments/list-equipments" replace />
                ),
              },
              { path: "staff/shifts", element: <ShiftManagementPage /> },
              { path: "staff/leave-requests", element: <StaffLeaveRequestsPage /> },
              { path: "notifications", element: <NotificationPage /> },
              {
                path: "statistics/user-count",
                element: <CustomerStatisticsPage />,
              },
              {
                path: "statistics/ticket-revenue",
                element: <TicketRevenueStatisticsPage />,
              },
              {
                path: "statistics/revenue",
                element: <RevenueStatisticsPage />,
              },
              {
                path: "statistics/rentals",
                element: <RentalStatisticsPage />,
              },
              {
                path: "statistics/monthly-tickets",
                element: <MonthlyTicketsPage />,
              },
              {
                path: "statistics/incidents",
                element: <IncidentStatisticsPage />,
              },
              { path: "staff/profiles", element: <StaffProfilesPage /> },
              { path: "staff/attendance", element: <StaffAttendancePage /> },
              {
                path: "staff/attendance/qr",
                element: <StaffQrAttendancePage />,
              },
              { path: "users", element: <UserManagementPage /> },
              { path: "coaches", element: <CoachListPage /> },
              {
                path: "coach-applications",
                element: <CoachApplicationsPage />,
              },
              { path: "roles/permissions", element: <RolePermissionsPage /> },
            ],
          },
          {
            element: <ProtectedRoute allowedRoles={["ADMIN", "LIFEGUARD"]} />,
            children: [
              {
                path: "safety/activate-alerts",
                element: <ActivateAlertPage />,
              },
              { path: "safety/alerts", element: <MonitoringAlertsPage /> },
              { path: "safety/thresholds", element: <ThresholdsPage /> },
              { path: "safety/incidents", element: <IncidentHistoryPage /> },
              { path: "safety/list-camera", element: <CameraListPage /> },
              {
                path: "safety/incident-history",
                element: <IncidentHistoryPage />,
              },
              { path: "water-quality", element: <WaterQualityPage /> },
              {
                path: "equipments/daily-inspections",
                element: <DailyInspectionPage />,
              },
            ],
          },
          {
            element: <ProtectedRoute allowedRoles={["ADMIN", "SALES"]} />,
            children: [
              { path: "tickets/pos", element: <OfflineSalesPage /> },
              { path: "tickets/daily-sales", element: <DailySalesPage /> },
              { path: "tickets/types", element: <TicketTypePage /> },
              { path: "tickets/scanQR", element: <TicketScannerPage /> },
              { path: "services", element: <ServicePage /> },
              {
                path: "inventory",
                element: <Navigate to="/admin/services" replace />,
              },
              { path: "rentals", element: <RentalPage /> },
              { path: "coupons", element: <VoucherPage /> },
              { path: "payments/waiting-invoices", element: <WaitingInvoicesPage /> },
              { path: "payments/invoices", element: <PaymentHistoryPage /> },
            ],
          },
          {
            element: <ProtectedRoute allowedRoles={["SALES", "LIFEGUARD"]} />,
            children: [
              {
                path: "staff/attendance/scan",
                element: <StaffAttendanceScanPage />,
              },
            ],
          },
        ],
      },
    ],
  },
]}]);

export default router;
