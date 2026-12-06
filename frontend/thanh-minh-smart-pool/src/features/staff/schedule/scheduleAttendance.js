import dayjs from "dayjs";
import { formatTime, statusLabel, statusColor } from "./scheduleUtils.js";

export const EMPLOYEE_STATUS_OPTIONS = [
  { value: "Scheduled", label: "Đã lên lịch" },
  { value: "Present", label: "Có mặt" },
  { value: "Completed", label: "Hoàn thành" },
  { value: "Cancelled", label: "Đã hủy" },
];

// Actual attendance timestamps are instants. Show the Vietnam wall-clock time
// (HH:mm) without inventing an attendance date, so overnight shifts keep the
// assignment's own work date in the date column.
export function formatVietnamClock(value) {
  if (!value) return "-";
  const parts = new Intl.DateTimeFormat("en-GB", {
    timeZone: "Asia/Ho_Chi_Minh",
    hour: "2-digit",
    minute: "2-digit",
    hourCycle: "h23",
  }).formatToParts(new Date(value));
  const part = (type) => parts.find((item) => item.type === type)?.value;
  return `${part("hour")}:${part("minute")}`;
}

export function formatWorkDate(value) {
  return value ? dayjs(value).format("DD/MM/YYYY") : "-";
}

function employeeStatusText(value) {
  const text = statusLabel(value);
  // Never surface a raw English enum value if an unexpected status appears.
  return text === value ? "Chưa xác định" : text;
}

export function toScheduleAttendanceRows(items = []) {
  return items.map((item) => ({
    id: item.id,
    workDate: item.workDate,
    workDateLabel: formatWorkDate(item.workDate),
    shiftName: item.shiftName || "-",
    startLabel: formatTime(item.startTime),
    checkInLabel: formatVietnamClock(item.checkInTime),
    endLabel: formatTime(item.endTime),
    checkOutLabel: formatVietnamClock(item.checkOutTime),
    statusText: employeeStatusText(item.status),
    statusTone: statusColor(item.status),
  }));
}
