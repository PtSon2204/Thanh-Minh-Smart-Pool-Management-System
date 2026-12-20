import { useState } from "react";
import { LeftOutlined, RightOutlined } from "@ant-design/icons";
import { Alert, Button, DatePicker, Spin } from "antd";
import dayjs from "dayjs";
import { useAuthStore } from "../../../features/auth/store/authStore";
import LeaveRequests from "../../../features/staff/components/LeaveRequests";
import { useScheduleEmployees, useStaffSchedulePage } from "../../../features/staff/hooks/useStaffs";
import { mondayFor, vietnamToday, weekDates } from "../../../features/staff/schedule/scheduleUtils";
import "../../../features/services/styles/serviceManagement.css";
import "../../../features/staff/styles/staffProfiles.css";
import "../../../features/staff/styles/staffSchedule.css";

export default function StaffLeaveRequestsPage() {
  const session = useAuthStore((state) => state.session);
  const role = session?.role?.toUpperCase();
  const isAdmin = role === "ADMIN";
  const isStaff = ["SALES", "LIFEGUARD"].includes(role);
  const roster = useScheduleEmployees(isAdmin);
  const [monday, setMonday] = useState(() => mondayFor(vietnamToday()));
  const week = weekDates(monday);
  const schedule = useStaffSchedulePage({
    scope: "self",
    sessionUserId: session?.id,
    params: {
      fromDate: dayjs(monday).subtract(1, "day").format("YYYY-MM-DD"),
      toDate: dayjs(monday).add(7, "day").format("YYYY-MM-DD"),
    },
    enabled: isStaff,
  });
  if (!isAdmin && !isStaff)
    return (
      <div className="service-list-page staff-profiles-page">
        <Alert
          type="warning"
          showIcon
          title="Không có quyền truy cập"
          description="Chỉ quản trị viên và nhân viên mới có thể xem đơn xin nghỉ."
        />
      </div>
    );
  if (!isAdmin)
    return (
      <div className="service-list-page staff-profiles-page">
        <section className="service-list-toolbar staff-schedule-toolbar" aria-label="Chọn tuần cho đơn xin nghỉ">
          <div className="service-list-filters staff-schedule-filters">
            <Button aria-label="Tuần trước" icon={<LeftOutlined />} onClick={() => setMonday(dayjs(monday).subtract(7, "day").format("YYYY-MM-DD"))} />
            <label className="service-filter-control">
              <span>Tuần chứa ngày</span>
              <DatePicker value={dayjs(monday)} format="DD/MM/YYYY" onChange={(value) => value && setMonday(mondayFor(value.format("YYYY-MM-DD")))} />
            </label>
            <Button aria-label="Tuần sau" icon={<RightOutlined />} onClick={() => setMonday(dayjs(monday).add(7, "day").format("YYYY-MM-DD"))} />
          </div>
        </section>
        {schedule.isLoading && (
          <div className="admin-management-state">
            <Spin aria-label="Đang tải lịch làm việc" />
          </div>
        )}
        {schedule.isError && (
          <Alert
            type="error"
            showIcon
            title="Không thể tải lịch làm việc"
            description="Không thể tải ca làm việc của bạn trong tuần này."
            action={<Button size="small" onClick={() => schedule.refetch()}>Thử lại</Button>}
          />
        )}
        <LeaveRequests
          key={monday}
          admin={false}
          assignments={(schedule.data?.items || []).filter((item) => week.includes(item.workDate))}
          employees={[]}
          sessionUserId={session?.id}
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
