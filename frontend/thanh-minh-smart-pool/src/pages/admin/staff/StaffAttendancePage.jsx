import dayjs from "dayjs";
import { useState } from "react";
import { ReloadOutlined } from "@ant-design/icons";
import {
  Alert,
  Button,
  Checkbox,
  DatePicker,
  Drawer,
  Empty,
  Input,
  message,
  Modal,
  Spin,
  TimePicker,
} from "antd";
import { useSearchParams } from "react-router-dom";
import { useAuthStore } from "../../../features/auth/store/authStore";
import StaffAttendanceTable from "../../../features/staff/components/StaffAttendanceTable";
import {
  useAttendanceHistory,
  useAttendanceSchedule,
  useCheckIn,
  useCheckOut,
  useCorrectAttendance,
} from "../../../features/staff/hooks/useStaffs";
import {
  formatTime,
  vietnamToday,
} from "../../../features/staff/schedule/scheduleUtils";
import {
  formatVietnamTime,
  serializeCorrectionTime,
  correctionTimeAllowed,
  earliestCorrectionCheckIn,
} from "../../../features/staff/schedule/attendanceCorrectionForm";
import { ServiceListHeader } from "../../../features/services/components/ServiceListChrome";
import "../../../features/services/styles/serviceManagement.css";
import "../../../components/shared/styles/adminActions.css";
import "../../../features/staff/styles/staffSchedule.css";
import "../../../features/staff/styles/staffAttendance.css";

const DATE_PATTERN = /^\d{4}-\d{2}-\d{2}$/;
const GUID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const vietnamDate = new Intl.DateTimeFormat("vi-VN", {
  dateStyle: "full",
  timeZone: "Asia/Ho_Chi_Minh",
});
const vietnamDateTime = new Intl.DateTimeFormat("vi-VN", {
  dateStyle: "full",
  timeStyle: "short",
  timeZone: "Asia/Ho_Chi_Minh",
});

function correctionDisabledTime(assignment, field, now) {
  const allowed = (hour, minute) => correctionTimeAllowed(
    `${String(hour).padStart(2, "0")}:${String(minute).padStart(2, "0")}`,
    assignment.workDate,
    assignment.startTime,
    field,
    now,
  );
  return {
    disabledHours: () => Array.from({ length: 24 }, (_, hour) => hour)
      .filter((hour) => !Array.from({ length: 60 }, (_, minute) => minute).some((minute) => allowed(hour, minute))),
    disabledMinutes: (hour) => Array.from({ length: 60 }, (_, minute) => minute)
      .filter((minute) => !allowed(hour, minute)),
    disabledSeconds: () => Array.from({ length: 59 }, (_, second) => second + 1),
  };
}

function correctionTimeRanges(assignment) {
  return {
    shift: `${formatTime(assignment.startTime)} – ${formatTime(assignment.endTime)}`,
    earliest: earliestCorrectionCheckIn(assignment.startTime),
  };
}

function isValidDate(value) {
  if (!DATE_PATTERN.test(value)) return false;
  const parsed = new Date(`${value}T00:00:00.000Z`);
  return (
    !Number.isNaN(parsed.getTime()) &&
    parsed.toISOString().slice(0, 10) === value
  );
}

function selectionFrom(searchParams) {
  const dates = searchParams.getAll("date");
  const shiftIds = searchParams.getAll("shiftId");
  const date = dates.length === 0 ? vietnamToday() : dates[0];
  const shiftId = shiftIds.length === 0 ? undefined : shiftIds[0];

  if (dates.length > 1 || !isValidDate(date))
    return {
      valid: false,
      error: "Tham số date phải có dạng YYYY-MM-DD hợp lệ.",
    };
  if (
    shiftIds.length > 1 ||
    (shiftIds.length > 0 && (!shiftId || !GUID_PATTERN.test(shiftId)))
  )
    return { valid: false, error: "Tham số shiftId phải là GUID hợp lệ." };
  return { valid: true, date, shiftId };
}

function groupByShift(assignments) {
  const groups = new Map();
  assignments.forEach((assignment) => {
    const current = groups.get(assignment.shiftId);
    if (current) {
      current.assignments.push(assignment);
      return;
    }
    groups.set(assignment.shiftId, {
      shift: assignment,
      assignments: [assignment],
    });
  });
  return [...groups.values()];
}

function formatWorkDate(value) {
  return vietnamDate.format(new Date(`${value}T12:00:00+07:00`));
}

function errorMessage(error) {
  const status = error?.response?.status;
  if (status === 409)
    return (
      error.response.data?.message ||
      "Lịch chấm công đã thay đổi. Hãy làm mới dữ liệu."
    );
  if (!status)
    return "Không xác định được kết quả thao tác. Dữ liệu đã được làm mới, không gửi lại thao tác.";
  if (status === 403) return "Bạn không có quyền chấm công cho ca này.";
  if (status === 404)
    return "Không tìm thấy phân công. Hãy làm mới dữ liệu trước khi thao tác lại.";
  return "Máy chủ không thể ghi nhận thao tác. Không gửi lại tự động.";
}

function withinManualLookback(workDate) {
  const today = vietnamToday();
  const daysAgo =
    (Date.parse(`${today}T00:00:00Z`) - Date.parse(`${workDate}T00:00:00Z`)) /
    86400000;
  return Number.isInteger(daysAgo) && daysAgo >= 0 && daysAgo <= 7;
}

function sourceLabel(value) {
  if (value === "QR") return "QR";
  if (value === "Manual") return "Thủ công";
  return "Không xác định";
}

function formatAuditTime(value) {
  return value ? vietnamDateTime.format(new Date(value)) : "Chưa ghi nhận";
}

export default function StaffAttendancePage() {
  const session = useAuthStore((state) => state.session);
  const isAdmin = session?.role?.toUpperCase() === "ADMIN";
  const [searchParams, setSearchParams] = useSearchParams();
  const selection = selectionFrom(searchParams);
  const attendance = useAttendanceSchedule(
    session?.id,
    selection.date,
    Boolean(isAdmin && selection.valid),
  );
  const checkIn = useCheckIn();
  const checkOut = useCheckOut();
  const correction = useCorrectAttendance();
  const [pendingId, setPendingId] = useState(null);
  const [errorContext, setErrorContext] = useState(null);
  const [refreshLocked, setRefreshLocked] = useState(false);
  const [manualAction, setManualAction] = useState(null);
  const [manualReason, setManualReason] = useState("");
  const [correctionForm, setCorrectionForm] = useState(null);
  const [historyAssignment, setHistoryAssignment] = useState(null);
  const [historyPage, setHistoryPage] = useState(1);
  const history = useAttendanceHistory(
    historyAssignment?.id,
    historyPage,
    Boolean(historyAssignment),
  );
  const groups = groupByShift(attendance.data?.items || []);
  const selectedGroup = selection.shiftId
    ? groups.find((group) => group.shift.shiftId === selection.shiftId)
    : undefined;
  const visibleGroups = selection.shiftId
    ? selectedGroup
      ? [selectedGroup]
      : []
    : groups;
  const actionsDisabled = Boolean(pendingId) || refreshLocked;
  const openedFromShortcut =
    searchParams.has("date") || Boolean(selection.shiftId);

  const refresh = async () => {
    if (!searchParams.has("date") && selection.date !== vietnamToday()) {
      setSearchParams({});
      return;
    }
    const result = await attendance.refetch();
    if (result.error) {
      message.error("Không thể làm mới dữ liệu chấm công.");
      return;
    }
    setRefreshLocked(false);
    message.success("Đã làm mới dữ liệu chấm công.");
  };

  const submitAction = async (assignment, action, reason) => {
    if (actionsDisabled) return;

    setPendingId(assignment.id);
    try {
      await (action === "check-in" ? checkIn : checkOut).mutateAsync({
        id: assignment.id,
        reason,
      });
      setErrorContext(null);
      message.success(
        action === "check-in" ? "Đã ghi nhận vào ca." : "Đã ghi nhận ra ca.",
      );
      return true;
    } catch (error) {
      const isNetworkFailure = !error?.response;
      let refreshFailed = false;
      if (error?.response?.status === 409 || isNetworkFailure) {
        const result = await attendance.refetch();
        refreshFailed = Boolean(result.error);
      }
      if (refreshFailed) setRefreshLocked(true);

      const detail = refreshFailed
        ? "Không thể xác minh trạng thái chấm công mới. Các thao tác bị khóa đến khi làm mới thành công."
        : errorMessage(error);
      setErrorContext({ assignment, action, detail });
      message.error(detail);
      return false;
    } finally {
      setPendingId(null);
    }
  };

  const confirmAction = (assignment, action) => {
    if (actionsDisabled) return;
    setManualAction({ assignment, action });
    setManualReason("");
  };

  const openCorrection = (assignment) => {
    if (!withinManualLookback(assignment.workDate)) {
      message.info("Chỉ được bổ sung hoặc điều chỉnh trong 7 ngày gần nhất.");
      return;
    }
    setCorrectionForm({
      assignment,
      updateCheckIn: !assignment.checkInTime,
      checkIn: formatVietnamTime(assignment.checkInTime),
      updateCheckOut: !assignment.checkOutTime,
      checkOut: formatVietnamTime(assignment.checkOutTime),
      reason: "",
    });
  };

  const openHistory = (assignment) => {
    setHistoryPage(1);
    setHistoryAssignment(assignment);
  };

  const submitCorrection = async () => {
    if (!correctionForm || actionsDisabled) return;
    const {
      assignment,
      updateCheckIn,
      updateCheckOut,
      checkIn: localCheckIn,
      checkOut: localCheckOut,
      reason,
    } = correctionForm;
    const { workDate, startTime } = assignment;
    const now = new Date();
    const checkInTime = updateCheckIn
      ? serializeCorrectionTime(localCheckIn, workDate, startTime, "checkIn", now)
      : null;
    const checkOutTime = updateCheckOut
      ? serializeCorrectionTime(localCheckOut, workDate, startTime, "checkOut", now)
      : null;
    const resultingCheckIn = updateCheckIn
      ? checkInTime
      : assignment.checkInTime;
    const resultingCheckOut = updateCheckOut
      ? checkOutTime
      : assignment.checkOutTime;
    if (!reason.trim()) {
      message.error("Nhập lý do bổ sung hoặc điều chỉnh.");
      return;
    }
    if (!updateCheckIn && !updateCheckOut) {
      message.error("Chọn ít nhất một giờ cần điều chỉnh.");
      return;
    }
    if ((updateCheckIn && !checkInTime) || (updateCheckOut && !checkOutTime)) {
      message.error("Chọn HH:mm trong ngày phân công, không trong tương lai; giờ vào không sớm hơn giới hạn hiển thị.");
      return;
    }
    if (resultingCheckOut && !resultingCheckIn) {
      message.error("Cần có giờ vào trước khi ghi nhận giờ ra.");
      return;
    }
    if (
      resultingCheckOut &&
      !(Date.parse(resultingCheckOut) > Date.parse(resultingCheckIn))
    ) {
      message.error("Giờ ra phải sau giờ vào.");
      return;
    }
    if (!assignment.updatedAt) {
      message.error(
        "Không có phiên bản lịch để xác minh. Hãy làm mới dữ liệu.",
      );
      return;
    }

    setPendingId(assignment.id);
    try {
      await correction.mutateAsync({
        id: assignment.id,
        updateCheckIn,
        checkInTime,
        updateCheckOut,
        checkOutTime,
        expectedUpdatedAtUtc: assignment.updatedAt,
        reason: reason.trim(),
      });
      setCorrectionForm(null);
      message.success("Đã lưu điều chỉnh chấm công và lịch sử kiểm toán.");
    } catch (error) {
      const result = await attendance.refetch();
      if (error?.response?.status === 409) {
        setCorrectionForm((form) => ({ ...form, stale: true }));
        message.error(
          "Lịch đã thay đổi. Đã tải lại dữ liệu; kiểm tra thông tin trước khi gửi thao tác mới.",
        );
      } else if (!error?.response) {
        setCorrectionForm((form) => ({ ...form, stale: true }));
        if (result.error) setRefreshLocked(true);
        message.error(
          result.error
            ? "Chưa xác định được kết quả. Không gửi lại; hãy làm mới dữ liệu trước khi tiếp tục."
            : "Chưa xác định được kết quả. Đã tải lại dữ liệu; hãy kiểm tra trạng thái trước khi gửi thao tác mới.",
        );
      } else {
        message.error(errorMessage(error));
      }
    } finally {
      setPendingId(null);
    }
  };

  const submitManualAction = async () => {
    if (!manualAction || !manualReason.trim()) {
      message.error("Nhập lý do chấm công thủ công.");
      return;
    }
    if (
      await submitAction(
        manualAction.assignment,
        manualAction.action,
        manualReason.trim(),
      )
    )
      setManualAction(null);
  };

  const correctionRanges = correctionForm
    ? correctionTimeRanges(correctionForm.assignment)
    : null;

  if (!isAdmin)
    return (
      <div className="service-list-page staff-schedule-page">
        <Alert
          type="warning"
          showIcon
          title="Không có quyền truy cập"
          description="Chỉ quản trị viên có thể chấm công thủ công."
        />
      </div>
    );
  if (!selection.valid)
    return (
      <div className="service-list-page staff-schedule-page">
        <ServiceListHeader title="Check-in / Check-out" />
        <Alert
          type="error"
          showIcon
          title="Liên kết chấm công không hợp lệ"
          description={selection.error}
          action={
            <Button onClick={() => setSearchParams({})}>Về hôm nay</Button>
          }
        />
      </div>
    );

  return (
    <div className="service-list-page staff-schedule-page staff-manual-attendance-page">
      <ServiceListHeader
        title={
          <>
            Check-in / Check-out{" "}
            <span className="staff-schedule-count">
              {attendance.isLoading
                ? "Đang tải…"
                : `${attendance.data?.totalCount ?? 0} phân công`}
            </span>
          </>
        }
        action={
          <div className="admin-action-group">
            {openedFromShortcut && (
              <Button
                disabled={Boolean(pendingId)}
                onClick={() => {
                  setSearchParams({});
                  setErrorContext(null);
                }}
              >
                Về hôm nay
              </Button>
            )}
            <DatePicker
              aria-label="Ngày chấm công"
              allowClear={false}
              value={dayjs(selection.date)}
              format="DD/MM/YYYY"
              disabled={Boolean(pendingId)}
              onChange={(value) => {
                if (value) {
                  setSearchParams({ date: value.format("YYYY-MM-DD") });
                  setErrorContext(null);
                  setRefreshLocked(false);
                }
              }}
            />
            <Button
              className="admin-action-button admin-action-button--primary"
              icon={<ReloadOutlined />}
              loading={attendance.isFetching}
              disabled={Boolean(pendingId)}
              onClick={refresh}
            >
              Làm mới
            </Button>
          </div>
        }
      />
      <section
        className="service-list-table staff-schedule-table"
        aria-label="Danh sách chấm công"
      >
        {errorContext && (
          <Alert
            type="error"
            showIcon
            message={`Không thể ${errorContext.action === "check-in" ? "vào ca" : "ra ca"} cho ${errorContext.assignment.employeeName || "nhân viên"}`}
            description={`${errorContext.detail} Ca: ${errorContext.assignment.shiftName || "Ca làm việc"} · Ngày: ${formatWorkDate(errorContext.assignment.workDate)}`}
          />
        )}
        {refreshLocked && (
          <Alert
            type="warning"
            showIcon
            message="Thao tác chấm công đang bị khóa"
            description="Hãy làm mới thành công trước khi thao tác lại."
          />
        )}
        {attendance.isLoading && (
          <div className="admin-management-state">
            <Spin size="large" />
          </div>
        )}
        {attendance.isError && (
          <Empty description="Không thể tải phân công trong ngày.">
            <Button icon={<ReloadOutlined />} onClick={refresh}>
              Thử lại
            </Button>
          </Empty>
        )}
        {!attendance.isLoading &&
          !attendance.isError &&
          visibleGroups.length === 0 && (
            <Empty
              description={
                selection.shiftId
                  ? "Không có phân công cho ca đã chọn trong ngày này."
                  : "Chưa có phân công trong ngày này."
              }
            />
          )}
        {!attendance.isLoading &&
          !attendance.isError &&
          visibleGroups.map((group) => (
            <section
              key={group.shift.shiftId}
              className="staff-week-shift-card"
            >
              <header className="staff-week-shift-heading">
                <strong>{group.shift.shiftName || "Ca làm việc"}</strong>
                <span>
                  {formatTime(group.shift.startTime)} -{" "}
                  {formatTime(group.shift.endTime)}
                </span>
              </header>
              <StaffAttendanceTable
                assignments={group.assignments}
                actionsDisabled={actionsDisabled}
                pendingId={pendingId}
                onAction={confirmAction}
                onCorrect={openCorrection}
                onHistory={openHistory}
                correctionAvailable={(assignment) =>
                  withinManualLookback(assignment.workDate)
                }
              />
            </section>
          ))}
      </section>
      <Modal
        title={`${manualAction?.action === "check-in" ? "Ghi nhận vào ca" : "Ghi nhận ra ca"} thủ công`}
        open={Boolean(manualAction)}
        onCancel={() => setManualAction(null)}
        okText="Ghi nhận"
        cancelText="Hủy"
        confirmLoading={pendingId === manualAction?.assignment.id}
        onOk={submitManualAction}
        destroyOnHidden
      >
        {manualAction && (
          <>
            <p>
              {manualAction.assignment.employeeName || "Nhân viên"} ·{" "}
              {manualAction.assignment.shiftName || "Ca làm việc"} ·{" "}
              {formatWorkDate(manualAction.assignment.workDate)}
            </p>
            <label className="staff-attendance-field">
              <span className="staff-attendance-field-label">
                Lý do bắt buộc
              </span>
              <Input.TextArea
                autoSize={{ minRows: 3, maxRows: 6 }}
                maxLength={500}
                value={manualReason}
                onChange={(event) => setManualReason(event.target.value)}
              />
            </label>
          </>
        )}
      </Modal>
      <Modal
        title={
          correctionForm?.assignment.checkInTime ||
          correctionForm?.assignment.checkOutTime
            ? "Điều chỉnh chấm công"
            : "Bổ sung chấm công"
        }
        open={Boolean(correctionForm)}
        onCancel={() => setCorrectionForm(null)}
        okText="Lưu điều chỉnh"
        cancelText="Hủy"
        confirmLoading={pendingId === correctionForm?.assignment.id}
        onOk={submitCorrection}
        okButtonProps={{ disabled: Boolean(correctionForm?.stale) }}
        destroyOnHidden
      >
        {correctionForm && (
          <div className="staff-attendance-correction-form">
            <p>
              {correctionForm.assignment.employeeName || "Nhân viên"} ·{" "}
              {correctionForm.assignment.shiftName || "Ca làm việc"} ·{" "}
                  {formatWorkDate(correctionForm.assignment.workDate)}
            </p>
            <p className="staff-attendance-helper">
              Ngày chấm công: {formatWorkDate(correctionForm.assignment.workDate)} (chỉ đọc). Thời gian Việt Nam (UTC+07:00).
              <br />
              <strong>Ca làm việc:</strong> {correctionRanges.shift}
              <br />
              <strong>Giờ vào sớm nhất:</strong> {correctionRanges.earliest}
              <br />
              <strong>Giờ ra:</strong> Sau giờ vào, có thể trước hoặc sau giờ kết thúc ca.
              <br />
              Chỉ điều chỉnh trong ngày phân công. Không hỗ trợ chuyển sang ngày khác. Giờ tương lai không được phép.
            </p>
            {correctionForm.stale && (
              <Alert
                type="warning"
                showIcon
                message="Dữ liệu đã thay đổi"
                description="Các giá trị đã nhập vẫn được giữ. Đóng biểu mẫu, kiểm tra dữ liệu mới rồi mở lại để xác nhận thay đổi."
              />
            )}
            <div className="staff-attendance-field">
              <Checkbox
                checked={correctionForm.updateCheckIn}
                onChange={(event) =>
                  setCorrectionForm((form) => ({
                    ...form,
                    updateCheckIn: event.target.checked,
                  }))
                }
              >
                Bổ sung hoặc điều chỉnh giờ vào
              </Checkbox>
              {correctionForm.assignment.checkInTime && (
                <small>
                  Hiện tại:{" "}
                  {formatAuditTime(correctionForm.assignment.checkInTime)} ·
                  Nguồn: {sourceLabel(correctionForm.assignment.checkInMethod)}
                </small>
              )}
              {correctionForm.updateCheckIn && (
                <TimePicker
                  aria-label="Giờ vào thực tế theo giờ Việt Nam"
                  format="HH:mm"
                  minuteStep={1}
                  showNow={false}
                  needConfirm={false}
                  value={correctionForm.checkIn ? dayjs(`${correctionForm.assignment.workDate}T${correctionForm.checkIn}:00`) : null}
                  disabledTime={() => correctionDisabledTime(correctionForm.assignment, "checkIn", new Date())}
                  onChange={(value) =>
                    setCorrectionForm((form) => ({
                      ...form,
                      checkIn: value?.format("HH:mm") || "",
                    }))
                  }
                />
              )}
            </div>
            <div className="staff-attendance-field">
              <Checkbox
                checked={correctionForm.updateCheckOut}
                onChange={(event) =>
                  setCorrectionForm((form) => ({
                    ...form,
                    updateCheckOut: event.target.checked,
                  }))
                }
              >
                Bổ sung hoặc điều chỉnh giờ ra
              </Checkbox>
              {correctionForm.assignment.checkOutTime && (
                <small>
                  Hiện tại:{" "}
                  {formatAuditTime(correctionForm.assignment.checkOutTime)} ·
                  Nguồn: {sourceLabel(correctionForm.assignment.checkOutMethod)}
                </small>
              )}
              {correctionForm.updateCheckOut && (
                <TimePicker
                  aria-label="Giờ ra thực tế theo giờ Việt Nam"
                  format="HH:mm"
                  minuteStep={1}
                  showNow={false}
                  needConfirm={false}
                  value={correctionForm.checkOut ? dayjs(`${correctionForm.assignment.workDate}T${correctionForm.checkOut}:00`) : null}
                  disabledTime={() => correctionDisabledTime(correctionForm.assignment, "checkOut", new Date())}
                  onChange={(value) =>
                    setCorrectionForm((form) => ({
                      ...form,
                      checkOut: value?.format("HH:mm") || "",
                    }))
                  }
                />
              )}
            </div>
            <label className="staff-attendance-field">
              <span className="staff-attendance-field-label">
                Lý do bắt buộc
              </span>
              <Input.TextArea
                autoSize={{ minRows: 3, maxRows: 6 }}
                maxLength={500}
                value={correctionForm.reason}
                onChange={(event) =>
                  setCorrectionForm((form) => ({
                    ...form,
                    reason: event.target.value,
                  }))
                }
              />
            </label>
          </div>
        )}
      </Modal>
      <Drawer
        title="Lịch sử chấm công"
        open={Boolean(historyAssignment)}
        onClose={() => setHistoryAssignment(null)}
        width={560}
        styles={{ wrapper: { maxWidth: "100vw" } }}
      >
        {historyAssignment && (
          <>
            <p>
              <strong>{historyAssignment.employeeName || "Nhân viên"}</strong> ·{" "}
              {historyAssignment.shiftName || "Ca làm việc"} ·{" "}
              {formatWorkDate(historyAssignment.workDate)}
            </p>
            {history.isLoading && (
              <div className="admin-management-state">
                <Spin />
              </div>
            )}
            {history.isError && (
              <Alert
                type="error"
                showIcon
                message="Không tải được lịch sử chấm công."
                description="Thử đóng và mở lại lịch sử sau khi kiểm tra kết nối."
              />
            )}
            {!history.isLoading &&
              !history.isError &&
              (history.data?.items || []).length === 0 && (
                <Empty description="Chưa có bản ghi lịch sử chấm công cho phân công này." />
              )}
            <div className="staff-attendance-history-list">
              {(history.data?.items || []).map((entry) => (
                <article
                  className="staff-attendance-history-entry"
                  key={entry.id}
                >
                  <header>
                    <strong>
                      {entry.action === "Correction"
                        ? "Bổ sung / điều chỉnh"
                        : entry.action === "CheckIn"
                          ? "Vào ca"
                          : "Ra ca"}
                    </strong>
                    <span>{formatAuditTime(entry.performedAtUtc)}</span>
                  </header>
                  <p>
                    Người thực hiện:{" "}
                    {entry.performedByUsername || entry.performedByUserId} ·
                    Cách ghi nhận: {sourceLabel(entry.method)}
                  </p>
                  <p>Lý do: {entry.reason || "Không có lý do được lưu"}</p>
                  <dl>
                    <dt>Trước</dt>
                    <dd>
                      Vào: {formatAuditTime(entry.beforeCheckInTime)} (
                      {sourceLabel(entry.beforeCheckInMethod)})
                    </dd>
                    <dd>
                      Ra: {formatAuditTime(entry.beforeCheckOutTime)} (
                      {sourceLabel(entry.beforeCheckOutMethod)})
                    </dd>
                    <dt>Sau</dt>
                    <dd>
                      Vào: {formatAuditTime(entry.afterCheckInTime)} (
                      {sourceLabel(entry.afterCheckInMethod)})
                    </dd>
                    <dd>
                      Ra: {formatAuditTime(entry.afterCheckOutTime)} (
                      {sourceLabel(entry.afterCheckOutMethod)})
                    </dd>
                  </dl>
                </article>
              ))}
            </div>
            {(history.data?.totalCount || 0) > 20 && (
              <div
                className="admin-action-group"
                aria-label="Trang lịch sử chấm công"
              >
                <Button
                  disabled={historyPage <= 1 || history.isFetching}
                  onClick={() => setHistoryPage((page) => page - 1)}
                >
                  Trang trước
                </Button>
                <span>
                  Trang {historyPage} /{" "}
                  {Math.ceil(history.data.totalCount / 20)}
                </span>
                <Button
                  disabled={
                    historyPage >= Math.ceil(history.data.totalCount / 20) ||
                    history.isFetching
                  }
                  onClick={() => setHistoryPage((page) => page + 1)}
                >
                  Trang sau
                </Button>
              </div>
            )}
          </>
        )}
      </Drawer>
    </div>
  );
}
