const UNKNOWN = "Chưa xác định";

export function scheduleResultStatusLabel(value) {
  return (
    {
      completed: "Hoàn thành",
      partial: "Hoàn thành một phần",
      conflict: "Xung đột lịch",
      skipped_ineligible: "Bỏ qua do nhân viên không đủ điều kiện",
      ready: "Sẵn sàng",
    }[value] || UNKNOWN
  );
}

export function scheduleDetailCodeLabel(value) {
  return (
    {
      employee_ineligible: "Nhân viên không đủ điều kiện",
      excluded_today_or_past: "Không tạo ca cho ngày hiện tại hoặc đã qua",
      exception_preserved: "Giữ ngoại lệ đã ghi nhận",
      shift_unavailable: "Ca không hoạt động",
      overlap: "Xung đột lịch",
      exact_tuple: "Phân công đã tồn tại",
      duty_unassigned: "Gỡ ca trực cần phân công lại",
      source_unavailable: "Lịch nguồn không còn phù hợp",
      leave_requires_all_generated_shifts: "Cần chọn toàn bộ ca theo hợp đồng",
      shift_started: "Ca đã bắt đầu",
      destination_unavailable: "Ca đích không hoạt động",
      destination_started: "Ca đích đã bắt đầu",
    }[value] || UNKNOWN
  );
}

export function taskStatusLabel(value) {
  return (
    {
      Scheduled: "Đã phân công",
      Unassigned: "Chưa phân công",
      InProgress: "Đang thực hiện",
      Completed: "Hoàn thành",
      Cancelled: "Đã hủy",
      Absent: "Vắng mặt",
      Pending: "Chờ xử lý",
      Approved: "Đã duyệt",
      Rejected: "Đã từ chối",
      Sent: "Đã gửi",
      Failed: "Thất bại",
    }[value] || UNKNOWN
  );
}

export function leaveStatusLabel(value) {
  return (
    { Pending: "Chờ xử lý", Approved: "Đã duyệt", Rejected: "Đã từ chối" }[
      value
    ] || UNKNOWN
  );
}

export function leaveStatusColor(value) {
  return (
    { Pending: "processing", Approved: "success", Rejected: "default" }[
      value
    ] || "default"
  );
}

export function employmentStatusLabel(value) {
  return (
    { Working: "Đang làm việc", Inactive: "Không hoạt động" }[value] || UNKNOWN
  );
}
