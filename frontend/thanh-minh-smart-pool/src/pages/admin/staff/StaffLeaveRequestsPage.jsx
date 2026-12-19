import { Alert, Spin } from "antd";
import { useAuthStore } from "../../../features/auth/store/authStore";
import LeaveRequests from "../../../features/staff/components/LeaveRequests";
import { useScheduleEmployees } from "../../../features/staff/hooks/useStaffs";
import "../../../features/services/styles/serviceManagement.css";
import "../../../features/staff/styles/staffProfiles.css";

export default function StaffLeaveRequestsPage() {
  const session = useAuthStore((state) => state.session);
  const isAdmin = session?.role?.toUpperCase() === "ADMIN";
  const roster = useScheduleEmployees(isAdmin);
  if (!isAdmin)
    return (
      <div className="service-list-page staff-profiles-page">
        <Alert
          type="warning"
          showIcon
          title="Không có quyền truy cập"
          description="Chỉ quản trị viên mới có thể quản lý yêu cầu Nghỉ/Bận."
        />
      </div>
    );
  return (
    <div className="service-list-page staff-profiles-page">
      {roster.isLoading && (
        <div className="admin-management-state">
          <Spin aria-label="Đang tải danh sách nhân viên" />
        </div>
      )}
      {roster.isError && (
        <Alert
          type="warning"
          showIcon
          title="Không thể tải danh sách nhân viên để lọc"
          description="Bộ lọc nhân viên tạm thời không khả dụng. Danh sách yêu cầu vẫn có thể xem."
        />
      )}
      <LeaveRequests
        admin
        assignments={[]}
        employees={roster.data || []}
        sessionUserId={session?.id}
      />
    </div>
  );
}
