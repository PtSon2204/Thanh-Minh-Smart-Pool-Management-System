import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { Alert, Button, Descriptions, Empty, Spin, Tag } from "antd";
import { Link } from "react-router-dom";
import { useAuthStore } from "../../../features/auth/store/authStore";
import QrScanner from "../../../features/qr/components/QrScanner";
import { QR_PURPOSE } from "../../../features/qr/utils/qrPurpose";
import {
  findPreviewAssignment,
  isQrPreviewActive,
  normalizeAttendanceAction,
  reconcileAttendanceScan,
  shouldShowExpiredQrNotice,
} from "../../../features/staff/state/attendanceQrScanState.js";
import { useStaffSchedulePage } from "../../../features/staff/hooks/useStaffs";
import { attendanceQrService } from "../../../features/staff/services/attendanceQrService.js";
import staffService from "../../../features/staff/services/staffService";
import {
  formatDate,
  formatTime,
  isOvernight,
  statusColor,
  statusLabel,
  vietnamToday,
} from "../../../features/staff/schedule/scheduleUtils";
import { ServiceListHeader } from "../../../features/services/components/ServiceListChrome";
import "../../../features/services/styles/serviceManagement.css";
import "../../../components/shared/styles/adminActions.css";
import "../../../features/staff/styles/staffSchedule.css";
import "../../../features/staff/styles/staffAttendance.css";

const VERIFIED_QR_PURPOSE = "StaffAttendance";

function formatServerTime(value) {
  if (!value || !Number.isFinite(Date.parse(value))) return "Không xác định";
  return new Intl.DateTimeFormat("vi-VN", {
    dateStyle: "short",
    timeStyle: "medium",
    timeZone: "Asia/Ho_Chi_Minh",
  }).format(new Date(value));
}

function assignmentSummary(assignment) {
  const overnight = isOvernight(assignment) ? " · Qua ngày" : "";
  return `${assignment.shiftName || "Ca làm việc"} · ${formatTime(assignment.startTime)} - ${formatTime(assignment.endTime)}${overnight}`;
}

function scanStatusLabel(value) {
  return (
    {
      Scheduled: "Chưa vào ca",
      Present: "Đã vào ca",
      Completed: "Đã ra ca",
      Cancelled: "Đã hủy",
    }[value] || statusLabel(value)
  );
}

export default function StaffAttendanceScanPage() {
  const session = useAuthStore((state) => state.session);
  const role = session?.role?.toUpperCase();
  const canScan = role === "SALES" || role === "LIFEGUARD";
  const [preview, setPreview] = useState(null);
  const [phase, setPhase] = useState("idle");
  const [notice, setNotice] = useState(null);
  const [locked, setLocked] = useState(false);
  const [now, setNow] = useState(() => Date.now());
  const submitClaimRef = useRef(false);
  const ownScheduleDate = preview?.verified.workDate || vietnamToday();
  const scheduleRange = useMemo(
    () => ({ fromDate: ownScheduleDate, toDate: ownScheduleDate }),
    [ownScheduleDate],
  );
  const ownSchedule = useStaffSchedulePage({
    scope: "self",
    sessionUserId: session?.id,
    params: scheduleRange,
    enabled: canScan,
  });
  const assignments = ownSchedule.data?.items || [];
  const assignment = preview
    ? findPreviewAssignment(assignments, preview.verified)
    : null;
  const currentState = preview
    ? reconcileAttendanceScan(assignments, preview.verified)
    : null;
  const tokenIsValid = preview && isQrPreviewActive(preview.verified, now);
  const canConfirm = Boolean(
    phase === "ready" &&
    !locked &&
    tokenIsValid &&
    assignment &&
    currentState === "unchanged" &&
    ownSchedule.isSuccess &&
    !ownSchedule.isFetching,
  );

  useEffect(() => {
    if (!preview) return undefined;
    const timer = window.setInterval(() => setNow(Date.now()), 1_000);
    return () => window.clearInterval(timer);
  }, [preview]);

  const readExactOwnSchedule = useCallback(async (verified) => {
    const result = await staffService.getCompleteSchedule("self", {
      fromDate: verified.workDate,
      toDate: verified.workDate,
    });
    return result.items || [];
  }, []);

  const handleDecoded = useCallback(
    async (qrPayload) => {
      if (
        locked ||
        phase === "previewing" ||
        phase === "submitting" ||
        !canScan
      )
        return;
      setNotice(null);
      setPreview(null);
      setPhase("previewing");

      try {
        const response = await attendanceQrService.preview(qrPayload);
        const action = normalizeAttendanceAction(response.action);
        if (
          response.purpose !== VERIFIED_QR_PURPOSE ||
          !response.shiftId ||
          !response.workDate ||
          !action
        ) {
          setPhase("readOnly");
          setNotice({
            type: "error",
            title: "Mã QR không hợp lệ",
            description:
              "Mã QR này không dùng để chấm công nhân viên. Hãy quét mã QR khác.",
          });
          return;
        }
        const verified = { ...response, action };
        setPreview({ qrPayload, verified });
        setPhase("ready");
      } catch {
        setPhase("readOnly");
        setNotice({
          type: "error",
          title: "Không thể kiểm tra mã QR",
          description: "Không thể kiểm tra mã QR này. Hãy thử quét lại.",
        });
      }
    },
    [canScan, locked, phase],
  );

  const confirmScan = useCallback(async () => {
    if (!preview || phase !== "ready" || locked || submitClaimRef.current)
      return;
    if (!isQrPreviewActive(preview.verified, Date.now())) {
      setPhase("readOnly");
      setNotice({
        type: "warning",
        title: "Mã QR đã hết hạn",
        description: "Mã QR này đã hết hạn. Hãy quét mã QR mới.",
      });
      return;
    }
    if (!canConfirm) return;
    submitClaimRef.current = true;
    setLocked(true);
    setNotice(null);
    setPhase("submitting");

    try {
      await attendanceQrService.scan(preview.qrPayload);
      setPhase("reconciling");
      const freshAssignments = await readExactOwnSchedule(preview.verified);
      await ownSchedule.refetch();
      const observed = reconcileAttendanceScan(
        freshAssignments,
        preview.verified,
      );
      if (observed === "recorded") {
        setPhase("complete");
        setNotice({
          type: "success",
          title:
            preview.verified.action === "CheckIn"
              ? "Đã vào ca thành công"
              : "Đã ra ca thành công",
          description: "Lịch làm việc của bạn đã được cập nhật.",
        });
        return;
      }
      setPhase("readOnly");
      setNotice({
        type: "warning",
        title: "Chưa thể xác nhận kết quả chấm công",
        description:
          "Vui lòng kiểm tra lịch làm việc của bạn trước khi quét lại.",
      });
    } catch {
      setPhase("reconciling");
      let observed;
      try {
        const freshAssignments = await readExactOwnSchedule(preview.verified);
        const refreshed = await ownSchedule.refetch();
        observed = refreshed.error
          ? "unavailable"
          : reconcileAttendanceScan(freshAssignments, preview.verified);
      } catch {
        observed = "unavailable";
      }
      if (observed === "recorded") {
        setPhase("complete");
        setNotice({
          type: "success",
          title: "Thao tác chấm công đã được ghi nhận",
          description:
            "Không cần quét lại. Vui lòng kiểm tra lịch làm việc của bạn.",
        });
        return;
      }
      if (
        observed === "unchanged" &&
        isQrPreviewActive(preview.verified, Date.now())
      ) {
        submitClaimRef.current = false;
        setLocked(false);
        setPhase("ready");
        setNotice({
          type: "warning",
          title: "Chưa rõ kết quả chấm công",
          description:
            "Vui lòng kiểm tra lịch làm việc của bạn trước khi xác nhận lại.",
        });
        return;
      }
      setPhase("readOnly");
      setNotice({
        type: "warning",
        title: "Không thể kiểm tra kết quả chấm công",
        description:
          "Vui lòng tải lại trang và kiểm tra lịch làm việc của bạn.",
      });
    }
  }, [canConfirm, locked, ownSchedule, phase, preview, readExactOwnSchedule]);

  const resetScanner = () => {
    submitClaimRef.current = false;
    setLocked(false);
    setPreview(null);
    setNotice(null);
    setPhase("idle");
  };

  if (!canScan)
    return (
      <div className="service-list-page staff-schedule-page">
        <Alert
          type="warning"
          showIcon
          title="Không có quyền truy cập"
          description="Chỉ nhân viên bán hàng và nhân viên cứu hộ có thể quét QR chấm công cá nhân."
        />
      </div>
    );

  return (
    <div className="service-list-page staff-schedule-page staff-attendance-scan-page">
      <ServiceListHeader
        title="Quét QR chấm công cá nhân"
        action={
          <Link to="/admin/staff/schedule">
            <Button>Lịch làm việc của tôi</Button>
          </Link>
        }
      />
      <section
        className="service-list-table staff-schedule-table"
        aria-label="Lịch làm việc của tôi"
      >
        <Alert
          type="info"
          showIcon
          title="Lịch làm việc của bạn"
          description="Lịch làm việc vẫn hiển thị khi không mở được máy ảnh. Mã QR không tự xác nhận bạn có mặt tại bể bơi."
        />
        {ownSchedule.isLoading && (
          <div className="admin-management-state">
            <Spin size="large" />
          </div>
        )}
        {ownSchedule.isError && (
          <Empty description="Không thể tải lịch làm việc cá nhân.">
            <Button onClick={() => ownSchedule.refetch()}>Thử lại</Button>
          </Empty>
        )}
        {!ownSchedule.isLoading &&
          !ownSchedule.isError &&
          assignments.length === 0 && (
            <Empty
              description={`Chưa có ca làm việc nào cho ngày ${formatDate(ownScheduleDate)}.`}
            />
          )}
        {!ownSchedule.isLoading &&
          !ownSchedule.isError &&
          assignments.map((item) => (
            <article className="staff-week-shift-card" key={item.id}>
              <header className="staff-week-shift-heading">
                <strong>{item.shiftName || "Ca làm việc"}</strong>
                <Tag color={statusColor(item.status)}>
                  {scanStatusLabel(item.status)}
                </Tag>
              </header>
              <span>
                {formatDate(item.workDate)} · {assignmentSummary(item)}
              </span>
            </article>
          ))}
      </section>

      <section
        className="service-list-table staff-schedule-table"
        aria-label="Quét và xác nhận chấm công"
      >
        <h2>Quét mã QR</h2>
        <p>
          Quét mã QR để vào ca hoặc ra ca. Hệ thống sẽ kiểm tra ca làm việc của
          bạn trước khi xác nhận.
        </p>
        {phase === "idle" && (
          <Button
            type="primary"
            onClick={() => {
              setNotice(null);
              setPhase("scanning");
            }}
          >
            Bắt đầu quét
          </Button>
        )}
        {phase === "scanning" && (
          <>
            <Button onClick={resetScanner}>Dừng quét</Button>
            <div className="staff-attendance-scanner">
              <QrScanner
                expectedPurpose={QR_PURPOSE.staff}
                onDecoded={handleDecoded}
              />
            </div>
          </>
        )}
        {phase === "previewing" && (
          <div className="admin-management-state">
            <Spin tip="Đang kiểm tra mã QR" />
          </div>
        )}
        {preview && (
          <Descriptions
            className="staff-schedule-alert"
            size="small"
            bordered
            column={{ xs: 1, sm: 2 }}
            title="Thông tin chấm công"
          >
            <Descriptions.Item label="Loại chấm công">
              {preview.verified.purpose === "StaffAttendance"
                ? "Chấm công nhân viên"
                : "Chưa xác định"}
            </Descriptions.Item>
            <Descriptions.Item label="Ca">
              {assignment
                ? assignmentSummary(assignment)
                : "Chưa có thông tin ca"}
            </Descriptions.Item>
            <Descriptions.Item label="Ngày làm việc">
              {formatDate(preview.verified.workDate)}
            </Descriptions.Item>
            <Descriptions.Item label="Thao tác">
              {preview.verified.action === "CheckIn" ? "Vào ca" : "Ra ca"}
            </Descriptions.Item>
            <Descriptions.Item label="Mã QR hết hạn lúc">
              {formatServerTime(preview.verified.tokenExpiresAtUtc)}
            </Descriptions.Item>
            <Descriptions.Item label="Lượt quét hết hạn lúc">
              {formatServerTime(preview.verified.sessionExpiresAtUtc)}
            </Descriptions.Item>
          </Descriptions>
        )}
        {phase === "ready" && ownSchedule.isFetching && (
          <Spin tip="Đang kiểm tra ca làm việc" />
        )}
        {preview &&
          !ownSchedule.isLoading &&
          !ownSchedule.isError &&
          !assignment && (
            <Alert
              className="staff-schedule-alert"
              type="warning"
              showIcon
              title="Không tìm thấy ca làm việc phù hợp"
              description="Mã QR này không khớp với ca làm việc của bạn trong ngày. Vui lòng kiểm tra lại lịch làm việc."
            />
          )}
        {preview &&
          assignment &&
          currentState !== "unchanged" &&
          currentState !== "recorded" && (
            <Alert
              className="staff-schedule-alert"
              type="warning"
              showIcon
              title="Ca làm việc không thể chấm công"
              description="Ca này đã được chấm công hoặc không còn phù hợp để chấm công."
            />
          )}
        {shouldShowExpiredQrNotice(phase, preview, tokenIsValid) && (
          <Alert
            className="staff-schedule-alert"
            type="warning"
            showIcon
            title="Mã QR đã hết hạn"
            description="Mã QR này đã hết hạn. Hãy quét mã QR mới."
          />
        )}
        {notice && (
          <Alert
            className="staff-schedule-alert"
            type={notice.type}
            showIcon
            title={notice.title}
            description={notice.description}
          />
        )}
        {canConfirm && (
          <div className="admin-action-group">
            <Button
              className="admin-action-button admin-action-button--primary"
              type="primary"
              onClick={confirmScan}
              loading={phase === "submitting"}
            >
              Xác nhận chấm công
            </Button>
          </div>
        )}
        {(phase === "complete" ||
          phase === "readOnly" ||
          (preview && !tokenIsValid)) && (
          <div className="admin-action-group staff-schedule-alert">
            <Button onClick={resetScanner}>Quét mã khác</Button>
          </div>
        )}
      </section>
    </div>
  );
}
