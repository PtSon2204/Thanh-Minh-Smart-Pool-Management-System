import { Button, Collapse, Empty, Tag, Tooltip } from "antd";
import { PlusOutlined, SwapOutlined, UserAddOutlined } from "@ant-design/icons";
import { canReplaceAssignment } from "./attendanceActions";
import { employmentStatusLabel } from "../staffStatusUi";
import {
  formatDate,
  formatTime,
  isOvernight,
  statusColor,
  statusLabel,
  vietnamToday,
  weekDates,
} from "./scheduleUtils";

function AssignmentTag({
  assignment,
  pending,
  onRemove,
  isAdmin,
  onCancel,
  onReplace,
  onRefill,
  cancelPending,
  replacePending,
  actionsDisabled,
}) {
  const label = pending
    ? assignment.employeeName
    : assignment.employeeName || "Nhân viên";
  const canRefill =
    !pending &&
    isAdmin &&
    assignment.status === "Cancelled" &&
    assignment.workDate >= vietnamToday();
  const hasActions =
    pending || (!pending && isAdmin && (assignment.status === "Scheduled" || canRefill));
  return (
    <div className="staff-week-assignment">
      <div className="staff-week-assignment-identity">
        <strong>{label}</strong>
        <Tag color={pending ? "cyan" : statusColor(assignment.status)}>
          {pending ? "Chưa lưu" : statusLabel(assignment.status)}
        </Tag>
      </div>
      {hasActions && (
        <div className="staff-week-assignment-actions">
          {pending && (
            <Button
              type="text"
              danger
              size="small"
              aria-label={`Bỏ phân công ${label}`}
              disabled={actionsDisabled}
              onClick={() => onRemove(assignment.localId)}
            >
              Bỏ
            </Button>
          )}
          {!pending && isAdmin && assignment.status === "Scheduled" && (
            <>
              {canReplaceAssignment(assignment) && (
                <Button
                  type="text"
                  size="small"
                  icon={<SwapOutlined />}
                  aria-label={`Thay nhân viên cho ca ${label}`}
                  onClick={() => onReplace(assignment)}
                  loading={replacePending}
                  disabled={actionsDisabled}
                >
                  Thay
                </Button>
              )}
              <Button
                type="text"
                size="small"
                danger
                aria-label={`Hủy phân công ${label}`}
                onClick={() => onCancel(assignment)}
                loading={cancelPending}
                disabled={actionsDisabled}
              >
                Hủy
              </Button>
            </>
          )}
          {canRefill && (
            <Tooltip
              title={
                assignment.refillClosed
                  ? "Đã khóa bổ sung"
                  : "Bổ sung nhân viên"
              }
            >
              <span className="staff-week-assignment-action-wrap">
                <Button
                  type="text"
                  size="small"
                  icon={<UserAddOutlined />}
                  disabled={actionsDisabled || assignment.refillClosed}
                  aria-label={
                    assignment.refillClosed
                      ? "Đã khóa bổ sung"
                      : "Bổ sung nhân viên"
                  }
                  onClick={() => onRefill(assignment)}
                >
                  Bổ sung
                </Button>
              </span>
            </Tooltip>
          )}
        </div>
      )}
    </div>
  );
}

function ShiftCard({
  shift,
  assignments,
  drafts,
  isAdmin,
  onAdd,
  onRemove,
  onAttendance,
  onCancel,
  onReplace,
  onRefill,
  cancelId,
  replaceId,
  actionsDisabled,
  draftsLocked,
  canAssign,
  activeShiftIds,
  activeShiftsStatus,
}) {
  const isActive =
    activeShiftsStatus === "ready" && activeShiftIds.has(shift.shiftId);
  const isInactive = activeShiftsStatus === "ready" && !isActive;
  const addDisabled =
    actionsDisabled ||
    !isActive ||
    !canAssign ||
    shift.workDate <= vietnamToday();
  const addExplanation = isInactive
    ? "Ca đã ngừng hoạt động. Lịch đã phân vẫn được giữ; không thể thêm nhân viên."
    : activeShiftsStatus === "loading"
      ? "Đang tải trạng thái ca. Không thể thêm nhân viên."
      : activeShiftsStatus === "unavailable"
        ? "Không thể xác minh trạng thái ca. Không thể thêm nhân viên."
        : null;

  return (
    <article className="staff-week-shift-card">
      <header className="staff-week-shift-heading">
        <strong>
          {shift.shiftName || shift.name}
          {isInactive && <Tag>Không hoạt động</Tag>}
        </strong>
        <span>
          {formatTime(shift.startTime)} - {formatTime(shift.endTime)}
          {isOvernight(shift) ? " · ngày sau" : ""}
        </span>
      </header>
      {isAdmin && assignments.length > 0 && (
        <Button
          type="link"
          size="small"
          disabled={actionsDisabled}
          onClick={() => onAttendance(shift)}
        >
          Chấm công
        </Button>
      )}
      {isAdmin && addExplanation && (
        <span className="staff-schedule-overnight">{addExplanation}</span>
      )}
      <div className="staff-week-assignment-list">
        {assignments.map((assignment) => (
          <AssignmentTag
            assignment={assignment}
            isAdmin={isAdmin}
            onCancel={onCancel}
            onReplace={onReplace}
            onRefill={onRefill}
            cancelPending={cancelId === assignment.id}
            replacePending={replaceId === assignment.id}
            actionsDisabled={actionsDisabled}
            key={assignment.id}
          />
        ))}
        {drafts.map((assignment) => (
          <AssignmentTag
            assignment={assignment}
            pending
            onRemove={onRemove}
            actionsDisabled={actionsDisabled || draftsLocked}
            key={assignment.localId}
          />
        ))}
      </div>
      {isAdmin && shift.workDate > vietnamToday() && (
        <Button
          className="staff-week-add"
          type="link"
          icon={<PlusOutlined />}
          onClick={() => !addDisabled && onAdd(shift)}
          disabled={addDisabled}
        >
          Thêm nhân viên
        </Button>
      )}
    </article>
  );
}

export default function ScheduleBoard({
  monday,
  assignments,
  drafts,
  isAdmin,
  employees,
  onAdd,
  onRemove,
  onAttendance,
  onCancel,
  onReplace,
  onRefill,
  cancelId,
  replaceId,
  actionsDisabled,
  draftsLocked,
  canAssign,
  activeShiftIds,
  activeShiftsStatus,
}) {
  const dates = weekDates(monday);
  const assignedCount = (employeeId) =>
    assignments.filter(
      (item) => item.employeeId === employeeId && item.status !== "Cancelled",
    ).length;
  return (
    <>
      <section className="staff-week-board" aria-label="Lịch tuần">
        {dates.map((workDate) => {
          const saved = assignments.filter(
            (item) => item.workDate === workDate,
          );
          const pending = drafts.filter((item) => item.workDate === workDate);
          const groups = new Map();
          [...saved, ...pending].forEach((item) => {
            const key = item.shiftId;
            const current = groups.get(key) || {
              shift: item,
              assignments: [],
              drafts: [],
            };
            current[item.localId ? "drafts" : "assignments"].push(item);
            groups.set(key, current);
          });
          return (
            <section
              className="staff-week-day"
              key={workDate}
              aria-label={`${dayjsLabel(workDate)}, ${formatDate(workDate)}`}
            >
              <header>
                <strong>{dayjsLabel(workDate)}</strong>
                <span>{formatDate(workDate)}</span>
              </header>
              {groups.size === 0 ? (
                <Empty
                  image={Empty.PRESENTED_IMAGE_SIMPLE}
                  description="Chưa có ca được phân"
                />
              ) : (
                [...groups.values()].map((group) => (
                  <ShiftCard
                    {...group}
                    isAdmin={isAdmin}
                    key={group.shift.shiftId}
                    onAdd={(shift) => onAdd({ ...shift, workDate })}
                    onRefill={onRefill}
                    onRemove={onRemove}
                    onAttendance={onAttendance}
                    onCancel={onCancel}
                    onReplace={onReplace}
                    cancelId={cancelId}
                    replaceId={replaceId}
                    actionsDisabled={actionsDisabled}
                    draftsLocked={draftsLocked}
                    canAssign={canAssign}
                    activeShiftIds={activeShiftIds}
                    activeShiftsStatus={activeShiftsStatus}
                  />
                ))
              )}
            </section>
          );
        })}
      </section>
      {isAdmin && (
        <Collapse
          className="staff-schedule-roster"
          items={[
            {
              key: "roster",
              label: `Nhân viên đủ điều kiện (${employees.length})`,
              children: employees.length ? (
                <div className="staff-roster-list">
                  {employees.map((employee) => (
                    <div key={employee.employeeId}>
                      <strong>{employee.name}</strong>
                      <span>{employmentStatusLabel(employee.employmentStatus)}</span>
                      <span>
                        {assignedCount(employee.employeeId)} ca trong tuần
                      </span>
                    </div>
                  ))}
                </div>
              ) : (
                <Empty description="Không có nhân viên đủ điều kiện." />
              ),
            },
          ]}
        />
      )}
    </>
  );
}

function dayjsLabel(date) {
  return [
    "Thứ Hai",
    "Thứ Ba",
    "Thứ Tư",
    "Thứ Năm",
    "Thứ Sáu",
    "Thứ Bảy",
    "Chủ Nhật",
  ][(new Date(`${date}T00:00:00`).getDay() + 6) % 7];
}
