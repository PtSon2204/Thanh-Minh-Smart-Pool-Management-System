import { useState, useEffect, useCallback, useRef } from "react";
import {
  Alert,
  Layout,
  Menu,
  Button,
  Avatar,
  Dropdown,
  Badge,
  Drawer,
  Grid,
  message,
  notification,
} from "antd";
import {
  MenuFoldOutlined,
  MenuUnfoldOutlined,
  DashboardOutlined,
  UserOutlined,
  SafetyCertificateOutlined,
  AuditOutlined,
  TeamOutlined,
  IdcardOutlined,
  TagOutlined,
  ToolOutlined,
  AppstoreOutlined,
  TransactionOutlined,
  BarChartOutlined,
  BellOutlined,
  MailOutlined,
  LogoutOutlined,
  LockOutlined,
  SecurityScanOutlined,
  AlertOutlined,
  ScheduleOutlined,
  // BookOutlined,
  ExperimentOutlined,
} from "@ant-design/icons";
import { Outlet, Link, useLocation, useNavigate } from "react-router-dom";
import { useAuthStore } from "../../features/auth/store/authStore";
import { notificationService } from "../../features/notifications/services/notificationService";
import {
  onReceiveNotification,
  onWaterQualityDanger,
  startSignalRConnection,
} from "../../services/signalrClient";
import authService from "../../features/auth/services/authService";
import { isLocalSafetyAlertEcho } from "../../features/safety/utils/localAlertEcho";
import { useTodayWaterQualityGate } from "../../features/waterQuality/hooks/useTodayWaterQualityGate";
import { getSessionRoles } from "../../features/auth/utils/sessionRoles";
import { useAlarmSound } from "../../features/safety/hooks/useAlarmSound";
import { useSafetyAlertSignalR } from "../../features/safety/hooks/useSafetyAlertSignalR";
import GlobalSafetyAlertsHost from "../../features/safety/components/GlobalSafetyAlertsHost";
import MandatoryChecklistOverlay from "../../features/equipments/components/MandatoryChecklistOverlay";
import logoImg from "../../assets/logo-be-boi-thanh-minh.png";
import "./AdminLayout.css";

const { Header, Sider, Content } = Layout;

function openKeysForPath(pathname, isAdmin = false) {
  if (pathname.startsWith("/admin/tickets/")) return ["/admin/tickets"];
  if (pathname === "/admin/staff/attendance/scan") return ["staff"];
  if (pathname.startsWith("/admin/staff/attendance"))
    return ["staff", "staff-attendance"];
  if (pathname === "/admin/staff/tasks") return [];
  if (pathname.startsWith("/admin/staff/")) return ["staff"];
  if (pathname.startsWith("/admin/equipments/")) return ["equipments"];
  if (
    pathname.startsWith("/admin/services") ||
    pathname.startsWith("/admin/inventory") ||
    pathname.startsWith("/admin/rentals")
  )
    return ["services"];
  if (pathname.startsWith("/admin/payments")) return ["payments"];
  if (pathname.startsWith("/admin/statistics") || (isAdmin && pathname === "/admin/water-quality")) return ["statistics"];
  if (pathname.startsWith("/admin/safety")) return ["safety"];
  return [];
}

const WATER_GATE_ALLOWED_KEY = "/admin/water-quality";

function hasAllowedMenuDescendant(item) {
  if (!item) return false;
  if (item.key === WATER_GATE_ALLOWED_KEY) return true;
  return Array.isArray(item.children) && item.children.some(hasAllowedMenuDescendant);
}

function lockMenuItemsForWaterGate(items) {
  return items.map((item) => {
    if (!item) return item;
    if (item.type === "group" && Array.isArray(item.children)) {
      return {
        ...item,
        children: lockMenuItemsForWaterGate(item.children),
      };
    }
    if (item.key === WATER_GATE_ALLOWED_KEY) {
      return item;
    }
    if (Array.isArray(item.children)) {
      const containsAllowed = hasAllowedMenuDescendant(item);
      return {
        ...item,
        disabled: !containsAllowed,
        icon: !containsAllowed ? <LockOutlined /> : item.icon,
        children: lockMenuItemsForWaterGate(item.children),
      };
    }
    const safeLabel =
      item.label?.type === Link ? <span>{item.label.props.children}</span> : item.label;
    return {
      ...item,
      disabled: true,
      icon: <LockOutlined />,
      label: safeLabel,
      title: "Vui lòng hoàn thành đo chất lượng nước hôm nay trước khi sử dụng chức năng khác",
    };
  });
}

export default function AdminLayout() {
  const location = useLocation();
  const { session } = useAuthStore();
  const navigate = useNavigate();
  const role = session?.role?.toUpperCase();
  const roles = getSessionRoles(session);
  const isCoach = roles.includes("COACH");
  const selectedMenuPath = location.pathname;
  const isAdmin = role === "ADMIN";
  const isLifeguard = role === "LIFEGUARD";
  const waterGate = useTodayWaterQualityGate();
  const mustMeasureWater = isLifeguard && waterGate.mustMeasureWater;
  const [collapsed, setCollapsed] = useState(false);
  const [mobileMenuOpen, setMobileMenuOpen] = useState(false);
  const screens = Grid.useBreakpoint();
  const isMobile = !screens.md;
  const [unreadCount, setUnreadCount] = useState(0);

  // Khả năng kéo dãn độ rộng sidebar (resizable sidebar)
  const [sidebarWidth, setSidebarWidth] = useState(() => {
    try {
      const saved = localStorage.getItem('admin_sidebar_width');
      const parsed = parseInt(saved, 10);
      return !isNaN(parsed) && parsed >= 220 && parsed <= 500 ? parsed : 260;
    } catch {
      return 260;
    }
  });
  const [isResizing, setIsResizing] = useState(false);
  const isResizingRef = useRef(false);

  const handleMouseDown = useCallback((e) => {
    e.preventDefault();
    isResizingRef.current = true;
    setIsResizing(true);
    document.body.style.cursor = 'col-resize';
    document.body.style.userSelect = 'none';

    const handleMouseMove = (moveEvent) => {
      if (!isResizingRef.current) return;
      const newWidth = Math.min(Math.max(moveEvent.clientX, 220), 500);
      setSidebarWidth(newWidth);
    };

    const handleMouseUp = (upEvent) => {
      if (!isResizingRef.current) return;
      isResizingRef.current = false;
      setIsResizing(false);
      document.body.style.cursor = '';
      document.body.style.userSelect = '';
      document.removeEventListener('mousemove', handleMouseMove);
      document.removeEventListener('mouseup', handleMouseUp);

      const finalWidth = Math.min(Math.max(upEvent.clientX, 220), 500);
      try {
        localStorage.setItem('admin_sidebar_width', String(finalWidth));
      } catch {
        // ignore
      }
    };

    document.addEventListener('mousemove', handleMouseMove);
    document.addEventListener('mouseup', handleMouseUp);
  }, []);

  const handleResetWidth = useCallback(() => {
    setSidebarWidth(260);
    try {
      localStorage.setItem('admin_sidebar_width', '260');
    } catch {
      // ignore
    }
  }, []);

  // Global Safety Alert — phát âm thanh cảnh báo trên mọi thiết bị đang kết nối
  const { startAlarm, stopAlarm } = useAlarmSound();
  const stopAlarmTimerRef = useRef(null);
  const [notifApi, notifContextHolder] = notification.useNotification();

  const handleGlobalAlert = useCallback(
    (payload) => {
      if (isLocalSafetyAlertEcho(payload)) return;
      startAlarm(payload.level);
      notifApi.error({
        message:
          payload.level === "EMERGENCY"
            ? "KHẨN CẤP — Cần cứu hộ ngay!"
            : "Cảnh báo an toàn",
        description: (
          <div>
            <div>
              <strong>Khu vực:</strong> {payload.zone}
            </div>
            {payload.description && (
              <div>
                <strong>Mô tả:</strong> {payload.description}
              </div>
            )}
            <div>
              <strong>Kích hoạt bởi:</strong> {payload.triggeredByName}
            </div>
          </div>
        ),
        duration: 30,
        placement: "topRight",
        icon: <AlertOutlined style={{ color: "#e31748" }} />,
        style: { borderLeft: "4px solid #e31748" },
      });
      if (stopAlarmTimerRef.current) clearTimeout(stopAlarmTimerRef.current);
      stopAlarmTimerRef.current = setTimeout(() => stopAlarm(), 30000);
    },
    [startAlarm, stopAlarm, notifApi],
  );

  useSafetyAlertSignalR({ onAlert: handleGlobalAlert, enabled: location.pathname !== '/admin/safety/activate-alerts' });

  useEffect(() => {
    return () => {
      if (stopAlarmTimerRef.current) clearTimeout(stopAlarmTimerRef.current);
      stopAlarm();
    };
  }, [stopAlarm]);

  useEffect(() => {
    const desktop = window.matchMedia("(min-width: 768px)");
    const closeMenu = () => setMobileMenuOpen(false);
    desktop.addEventListener("change", closeMenu);
    return () => desktop.removeEventListener("change", closeMenu);
  }, []);

  useEffect(() => {
    if (!isAdmin) return undefined;
    const unsubDanger = onWaterQualityDanger((payload) => {
      if (location.pathname === "/admin") return;
      const logId = payload?.id || payload?.Id;
      const notifKey = `wq-danger-${logId || Date.now()}`;
      const phVal = payload?.phValue ?? payload?.PhValue;
      const cloVal = payload?.freeChlorineMgL ?? payload?.FreeChlorineMgL;
      const summary = payload?.message || payload?.Message || payload?.recommendation || payload?.Recommendation;
      notifApi.error({
        key: notifKey,
        message: payload?.title || payload?.Title || "CẢNH BÁO NƯỚC VƯỢT NGƯỠNG AN TOÀN",
        description: (
          <div>
            <div>
              {summary || `Chỉ số đo pH ${phVal ?? '--'}, Clo ${cloVal ?? '--'} mg/L vượt ngưỡng an toàn.`}
            </div>
            <div style={{ marginTop: 10 }}>
              <Button
                type="primary"
                danger
                size="small"
                onClick={() => {
                  notifApi.destroy(notifKey);
                  navigate(logId ? `/admin/water-quality?logId=${logId}` : "/admin/water-quality");
                }}
              >
                Kiểm tra &amp; Xét đóng cửa bể
              </Button>
            </div>
          </div>
        ),
        placement: "topRight",
        duration: 20,
        icon: <ExperimentOutlined style={{ color: "#cf1322" }} />,
        style: { borderLeft: "4px solid #cf1322" },
      });
    });
    return () => unsubDanger();
  }, [isAdmin, location.pathname, navigate, notifApi]);

  useEffect(() => {
    if (!isAdmin) return undefined;
    const fetchUnread = async () => {
      try {
        const res = await notificationService.getNotifications({
          page: 1,
          pageSize: 1,
        });
        if (res && typeof res.unreadCount === "number") {
          setUnreadCount(res.unreadCount);
        }
      } catch {
        // ignored
      }
    };
    fetchUnread();
    startSignalRConnection();
    const unsub = onReceiveNotification(() => {
      setUnreadCount((prev) => prev + 1);
    });
    const interval = setInterval(fetchUnread, 30000);
    return () => {
      clearInterval(interval);
      unsub();
    };
  }, [location.pathname, isAdmin]);

  const roleLabelMap = {
    ADMIN: "Quản trị viên",
    COACH: "Huấn luyện viên",
    LIFEGUARD: "Nhân viên cứu hộ",
    SALES: "Nhân viên bán vé",
  };
  const roleDisplay =
    isCoach && role === "CUSTOMER"
      ? "Khách hàng · Coach"
      : roleLabelMap[role] || (isAdmin ? "Quản trị viên" : "Nhân viên");

  const menuGroups = [
    {
      type: "group",
      key: "grp-overview",
      label: "Tổng quan",
      children: [
        isAdmin && {
          key: "/admin",
          icon: <DashboardOutlined />,
          label: <Link to="/admin">Bảng điều khiển</Link>,
        },
      ].filter(Boolean),
    },
    {
      type: "group",
      key: "grp-users-classes",
      label: "Đào tạo & Người dùng",
      children: [
        isAdmin && {
          key: "/admin/users",
          icon: <UserOutlined />,
          label: <Link to="/admin/users">Quản lý người dùng</Link>,
        },
        isAdmin && {
          key: "/admin/coaches",
          icon: <TeamOutlined />,
          label: <Link to="/admin/coaches">Danh sách Coach</Link>,
        },
        isAdmin && {
          key: "/admin/roles/permissions",
          icon: <SafetyCertificateOutlined />,
          label: <Link to="/admin/roles/permissions">Phân quyền vai trò</Link>,
        },
        isAdmin && {
          key: "/admin/coach-applications",
          icon: <AuditOutlined />,
          label: <Link to="/admin/coach-applications">Duyệt Coach</Link>,
        },
      ].filter(Boolean),
    },
    {
      type: "group",
      key: "grp-operations",
      label: "Vận hành bể bơi",
      children: [
        (isAdmin || role === "SALES" || isLifeguard) && {
          key: "staff",
          icon: <TeamOutlined />,
          label: isAdmin ? "Quản lý nhân viên" : "Lịch làm việc và chấm công",
          children: [
            isAdmin && {
              key: "staff-attendance",
              label: "Chấm công nhân viên",
              children: [
                {
                  key: "/admin/staff/attendance",
                  label: (
                    <Link to="/admin/staff/attendance">Check-in / Check-out</Link>
                  ),
                },
                {
                  key: "/admin/staff/attendance/qr",
                  label: <Link to="/admin/staff/attendance/qr">Chấm công QR</Link>,
                },
              ],
            },
            (role === "SALES" || role === "LIFEGUARD") && {
              key: "/admin/staff/attendance/scan",
              label: (
                <Link to="/admin/staff/attendance/scan">
                  Quét QR chấm công cá nhân
                </Link>
              ),
            },
            isAdmin && {
              key: "/admin/staff/shifts",
              label: <Link to="/admin/staff/shifts">Ca làm việc</Link>,
            },
            {
              key: "/admin/staff/schedule",
              label: <Link to="/admin/staff/schedule">Lịch làm việc</Link>,
            },
            {
              key: "/admin/staff/leave-requests",
              label: (
                <Link to="/admin/staff/leave-requests">Đơn xin nghỉ</Link>
              ),
            },
            isAdmin && {
              key: "/admin/staff/profiles",
              label: <Link to="/admin/staff/profiles">Hồ sơ nhân viên</Link>,
            },
          ].filter(Boolean),
        },
        (isAdmin || isLifeguard) && {
          key: "/admin/staff/tasks",
          icon: <ScheduleOutlined />,
          label: <Link to="/admin/staff/tasks">Công việc hằng ngày</Link>,
        },
        (isAdmin || isLifeguard) && {
          key: "safety",
          icon: <SecurityScanOutlined />,
          label: "Giám sát an toàn",
          children: [
            {
              key: "/admin/safety/list-camera",
              label: <Link to="/admin/safety/list-camera">Danh sách camera</Link>,
            },
            {
              key: "/admin/safety/thresholds",
              label: <Link to="/admin/safety/thresholds">Ngưỡng cảnh báo AI</Link>,
            },
            {
              key: "/admin/safety/alerts",
              label: <Link to="/admin/safety/alerts">Cảnh báo camera</Link>,
            },
            {
              key: "/admin/safety/activate-alerts",
              label: (
                <Link to="/admin/safety/activate-alerts">Kích hoạt cảnh báo</Link>
              ),
            },
            {
              key: "/admin/safety/incidents",
              label: <Link to="/admin/safety/incidents">Lịch sử sự cố</Link>,
            },
          ].filter(Boolean),
        },
        isLifeguard && {
          key: "/admin/water-quality",
          icon: <ExperimentOutlined />,
          label: <Link to="/admin/water-quality">Chất lượng nước</Link>,
        },
        isAdmin && {
          key: "equipments",
          icon: <ToolOutlined />,
          label: "Quản lý thiết bị",
          children: [
            {
              key: "/admin/equipments/daily-inspections",
              label: (
                <Link to="/admin/equipments/daily-inspections">
                  Kiểm tra đầu ca (Checklist)
                </Link>
              ),
            },
            isAdmin && {
              key: "/admin/equipments/list-equipments",
              label: (
                <Link to="/admin/equipments/list-equipments">
                  Danh sách thiết bị
                </Link>
              ),
            },
            isAdmin && {
              key: "/admin/equipments/inspection-history",
              label: (
                <Link to="/admin/equipments/inspection-history">
                  Lịch sử kiểm tra
                </Link>
              ),
            },
            isAdmin && {
              key: "/admin/equipments/operations",
              label: (
                <Link to="/admin/equipments/operations">
                  Quản lý vận hành bể
                </Link>
              ),
            },
          ].filter(Boolean),
        },
      ].filter(Boolean),
    },
    {
      type: "group",
      key: "grp-business",
      label: "Kinh doanh & Dịch vụ",
      children: [
        (isAdmin || role === "SALES") && {
          key: "/admin/tickets",
          icon: <IdcardOutlined />,
          label: "Quản lý vé",
          children: [
            {
              key: "/admin/tickets/scanQR",
              label: <Link to="/admin/tickets/scanQR">Quét QR vào cổng</Link>,
            },
            {
              key: "/admin/tickets/types",
              label: <Link to="/admin/tickets/types">Loại vé</Link>,
            },
            {
              key: "/admin/tickets/pos",
              label: <Link to="/admin/tickets/pos">Bán vé tại quầy (POS)</Link>,
            },
            {
              key: "/admin/tickets/daily-sales",
              label: <Link to="/admin/tickets/daily-sales">Vé bán trong ngày</Link>,
            },
          ],
        },
        (isAdmin || role === "SALES") && {
          key: "/admin/coupons",
          icon: <TagOutlined />,
          label: <Link to="/admin/coupons">Quản lý mã giảm giá</Link>,
        },
        (isAdmin || role === "SALES") && {
          key: "services",
          className: "admin-service-menu",
          icon: <AppstoreOutlined />,
          label: "Dịch vụ cho thuê",
          children: [
            {
              key: "/admin/services",
              label: <Link to="/admin/services">Đồ cho thuê</Link>,
            },
            {
              key: "/admin/rentals",
              label: <Link to="/admin/rentals">Giao dịch cho thuê</Link>,
            },
          ],
        },
        (isAdmin || role === "SALES") && {
          key: "payments",
          icon: <TransactionOutlined />,
          label: "Thanh toán và giao dịch",
          children: [
            {
              key: "/admin/payments/waiting-invoices",
              label: <Link to="/admin/payments/waiting-invoices">Hàng chờ thanh toán</Link>,
            },
            {
              key: "/admin/payments/invoices",
              label: <Link to="/admin/payments/invoices">Lịch sử thanh toán</Link>,
            },
          ],
        },
        isAdmin && {
          key: "/admin/notifications",
          icon: <MailOutlined />,
          label: <Link to="/admin/notifications">Thông báo & Email</Link>,
        },
      ].filter(Boolean),
    },
    {
      type: "group",
      key: "grp-reports",
      label: "Báo cáo & Thống kê",
      children: [
        isAdmin && {
          key: "statistics",
          icon: <BarChartOutlined />,
          label: "Thống kê",
          children: [
            {
              key: "/admin/statistics/rentals",
              label: <Link to="/admin/statistics/rentals">Thống kê chi phí thuê đồ</Link>,
            },
            {
              key: "/admin/statistics/revenue",
              label: <Link to="/admin/statistics/revenue">Thống kê doanh thu</Link>,
            },
            {
              key: "/admin/statistics/ticket-revenue",
              label: (
                <Link to="/admin/statistics/ticket-revenue">
                  Thống kê bán vé
                </Link>
              ),
            },
            {
              key: "/admin/statistics/user-count",
              label: (
                <Link to="/admin/statistics/user-count">
                  Thống kê số lượng khách
                </Link>
              ),
            },
            {
              key: "/admin/statistics/incidents",
              label: <Link to="/admin/statistics/incidents">Thống kê sự cố</Link>,
            },
            {
              key: "/admin/water-quality",
              label: (
                <Link to="/admin/water-quality">Thống kê chất lượng nước</Link>
              ),
            },
          ],
        },
      ].filter(Boolean),
    },
  ];

  const visibleMenuGroups = menuGroups.filter(
    (group) => group.children && group.children.length > 0,
  );
  const menuItems = mustMeasureWater
    ? lockMenuItemsForWaterGate(visibleMenuGroups)
    : visibleMenuGroups;

  const handleLogout = async () => {
    try {
      await authService.logout();
    } catch {
      message.warning(
        "Không thể xác nhận đăng xuất với máy chủ. Phiên trên thiết bị đã được xóa.",
      );
    }
    navigate("/dang-nhap", { replace: true });
  };

  const handleUserMenuClick = ({ key }) => {
    if (key === "logout") {
      void handleLogout();
      return;
    }
    if (mustMeasureWater) {
      return;
    }
    if (key === "profile") {
      navigate("/ho-so");
    } else if (key === "change-password") {
      navigate("/admin/doi-mat-khau");
    }
  };

  const userMenu = {
    items: [
      {
        key: "profile",
        icon: mustMeasureWater ? <LockOutlined /> : <UserOutlined />,
        label: "Hồ sơ cá nhân",
        disabled: mustMeasureWater,
      },
      {
        key: "change-password",
        icon: <LockOutlined />,
        label: "Đổi mật khẩu",
        disabled: mustMeasureWater,
      },
      { type: "divider" },
      {
        key: "logout",
        icon: <LogoutOutlined />,
        label: "Đăng xuất",
        danger: true,
      },
    ],
    onClick: handleUserMenuClick,
  };

  return (
    <>
      {notifContextHolder}
      <GlobalSafetyAlertsHost />
      <MandatoryChecklistOverlay />
      <Layout
        className="admin-layout"
        style={{ minHeight: "100vh", background: "#e2e8f0" }}
      >
        {isMobile ? (
          <Drawer
            title="Thanh Minh Admin"
            placement="left"
            width={280}
            open={mobileMenuOpen}
            onClose={() => setMobileMenuOpen(false)}
            rootClassName="admin-navigation-drawer"
          >
            <Menu
              mode="inline"
              selectedKeys={[selectedMenuPath]}
              defaultOpenKeys={openKeysForPath(location.pathname, isAdmin)}
              items={menuItems}
              onClick={() => setMobileMenuOpen(false)}
            />
          </Drawer>
        ) : (
          <Sider
            trigger={null}
            collapsible
            collapsed={collapsed}
            width={sidebarWidth}
            className={`admin-sidebar ${isResizing ? "is-resizing" : ""}`}
          >
            {!collapsed && (
              <div
                className="admin-sidebar-resizer"
                onMouseDown={handleMouseDown}
                onDoubleClick={handleResetWidth}
                title="Kéo sang phải/trái để chỉnh độ rộng sidebar (nhấp đúp để đặt lại 260px)"
              >
                <div className="admin-sidebar-resizer-line" />
              </div>
            )}
            <div className="bubbles-container">
              <div className="bubble" />
              <div className="bubble" />
              <div className="bubble" />
              <div className="bubble" />
              <div className="bubble" />
              <div className="bubble" />
              <div className="bubble" />
            </div>
            <div className="admin-logo">
              {collapsed ? (
                <div className="admin-logo-collapsed-box" title="Bể bơi Thanh Minh">
                  <img src={logoImg} alt="Logo" className="admin-logo-img-collapsed" />
                </div>
              ) : (
                <div className="admin-logo-expanded-box">
                  <img src={logoImg} alt="Logo" className="admin-logo-img" />
                  <div className="admin-logo-text-group">
                    <span className="admin-logo-text">Bể bơi Thanh Minh</span>
                    </div>
                </div>
              )}
            </div>
            <Menu
              mode="inline"
              selectedKeys={[selectedMenuPath]}
              defaultOpenKeys={openKeysForPath(location.pathname, isAdmin)}
              items={menuItems}
              style={{
                borderRight: 0,
                marginTop: 16,
                position: "relative",
                zIndex: 10,
                overflowY: "auto",
                height: "calc(100vh - 80px)",
              }}
            />
          </Sider>
        )}
        <Layout style={{ background: "#f4f7fb", minWidth: 0 }}>
          <Header
            className="admin-header"
            style={{
              padding: "0 24px",
              background: "#ffffff",
              display: "flex",
              alignItems: "center",
              justifyContent: "space-between",
              borderBottom: "1px solid #e6e9ec",
              boxShadow: "0 1px 4px rgba(0, 21, 41, 0.04)",
              zIndex: 1,
            }}
          >
            <div style={{ display: "flex", alignItems: "center" }}>
              <Button
                type="text"
                icon={
                  isMobile || collapsed ? (
                    <MenuUnfoldOutlined />
                  ) : (
                    <MenuFoldOutlined />
                  )
                }
                aria-label={
                  isMobile
                    ? "Mở menu quản trị"
                    : collapsed
                      ? "Mở rộng menu quản trị"
                      : "Thu gọn menu quản trị"
                }
                aria-expanded={isMobile ? mobileMenuOpen : !collapsed}
                onClick={() =>
                  isMobile ? setMobileMenuOpen(true) : setCollapsed(!collapsed)
                }
                style={{
                  fontSize: "16px",
                  width: 64,
                  height: 64,
                  marginLeft: isMobile ? -16 : -24,
                }}
              />
            </div>

            <div className="admin-header-actions">
              {isAdmin && (
                <Link
                  to="/admin"
                  style={{ display: "inline-flex" }}
                  title="Thông báo hệ thống (tại Bảng điều khiển)"
                >
                  <Badge count={unreadCount} size="small" overflowCount={99}>
                    <Button
                      type="text"
                      shape="circle"
                      aria-label="Thông báo hệ thống tại Bảng điều khiển"
                      icon={<BellOutlined style={{ fontSize: 18 }} />}
                    />
                  </Badge>
                </Link>
              )}
              <Dropdown
                menu={userMenu}
                placement="bottomRight"
                trigger={["click"]}
              >
                <button
                  type="button"
                  className="admin-account-trigger"
                  aria-label="Menu tài khoản"
                >
                  <Avatar
                    style={{ backgroundColor: "#0068ff" }}
                    icon={<UserOutlined />}
                  />
                  <span className="admin-account-name">
                    {session?.username
                      ? `${session.username} (${roleDisplay})`
                      : roleDisplay}
                  </span>
                </button>
              </Dropdown>
            </div>
          </Header>
          {mustMeasureWater && location.pathname !== WATER_GATE_ALLOWED_KEY && (
            <Alert
              type="warning"
              showIcon
              title="Yêu cầu đo chất lượng nước đầu ngày"
              description={
                waterGate.data?.reason ||
                "Bạn có lịch trực/đo nước hôm nay. Vui lòng hoàn thành đo chất lượng nước trước khi sử dụng các chức năng khác."
              }
              style={{ margin: "16px 24px 0" }}
            />
          )}
          <Content className="admin-content" style={{ minHeight: 280 }}>
            <Outlet />
          </Content>
        </Layout>
      </Layout>
    </>
  );
}
