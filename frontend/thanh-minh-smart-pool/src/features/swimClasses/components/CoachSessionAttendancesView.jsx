import { useEffect, useState } from "react";
import {
  Alert,
  Button,
  Empty,
  Image,
  Input,
  Modal,
  Pagination,
  Select,
  Spin,
  Tag,
  message,
} from "antd";
import {
  ArrowLeftOutlined,
  CameraOutlined,
  EditOutlined,
  ReloadOutlined,
} from "@ant-design/icons";
import { useLocation, useNavigate, useParams } from "react-router-dom";
import { useAuthStore } from "../../auth/store/authStore";
import {
  useRecordClassAttendance,
  useSessionAttendances,
  useUpdateClassProgressNote,
} from "../hooks/useClassAttendances";
import { useSwimClassDetail } from "../hooks/useSwimClasses";
import { attendanceStatus } from "../utils/classAttendance";
import { formatVietnamTime } from "../utils/classSchedule";
import { classServerMessage } from "../utils/classDisplay";
import CameraCaptureModal from "../../equipments/components/CameraCaptureModal";
import "../styles/classAttendance.css";

export default function CoachSessionAttendancesView() {
  const { classId, sessionId } = useParams();
  const navigate = useNavigate();
  const location = useLocation();
  const coachId = useAuthStore((state) => state.session?.id);

  const [status, setStatus] = useState("all");
  const [pageIndex, setPageIndex] = useState(1);
  const [selected, setSelected] = useState(null);
  const [modalMode, setModalMode] = useState(null);
  const [progressNote, setProgressNote] = useState("");
  const [image, setImage] = useState(null);
  const [imagePreview, setImagePreview] = useState(null);
  const [cameraOpen, setCameraOpen] = useState(false);
  const [error, setError] = useState(null);
  const [now, setNow] = useState(() => Date.now());

  const params = {
    pageIndex,
    pageSize: 10,
    ...(status !== "all" ? { status } : {}),
  };

  const attendances = useSessionAttendances(
    classId,
    sessionId,
    coachId,
    params,
  );

  const record = useRecordClassAttendance(classId, sessionId);
  const updateNote = useUpdateClassProgressNote(classId, sessionId);
  const classDetail = useSwimClassDetail(classId, coachId, 'coach');
  const items = attendances.data?.items || [];
  const session = classDetail.data?.sessions?.find((item) => item.id === sessionId);
  const endsAt = session?.endsAt || location.state?.endsAt;
  const startsAt = session?.startsAt || location.state?.startsAt;
  const classStatus = classDetail.data?.status || location.state?.classStatus;
  const canRecordAttendance = Boolean(
    classStatus === "Active" && session?.status === "Scheduled" && endsAt &&
    now < Date.parse(endsAt) + 30 * 60_000,
  );

  const isSessionOngoing = Boolean(
    endsAt && Date.parse(endsAt) >= now,
  );
  const canEditNote = Boolean(["Active", "Completed"].includes(classStatus) && selected?.attendanceId && endsAt &&
    Date.parse(endsAt) <= now && ["Scheduled", "Completed"].includes(session?.status));

  useEffect(() => {
    const timer = setInterval(() => {
      setNow(Date.now());
    }, 1000);

    return () => clearInterval(timer);
  }, []);

  useEffect(() => {
    return () => {
      if (imagePreview) {
        URL.revokeObjectURL(imagePreview);
      }
    };
  }, [imagePreview]);

  function handleImageChange(file) {
    setImage(file);
    setImagePreview(file ? URL.createObjectURL(file) : null);
  }

  function resetModal() {
    setSelected(null);
    setModalMode(null);
    setProgressNote("");
    handleImageChange(null);
    setCameraOpen(false);
    setError(null);
  }

  function close() {
    if (record.isPending || updateNote.isPending) return;
    resetModal();
  }

  function choose(item, mode) {
    setSelected(item);
    setModalMode(mode);
    setProgressNote(item.progressNote || "");
    handleImageChange(null);
    setError(null);
  }

  async function saveNote() {
    if (!selected || modalMode !== "note" || !canEditNote || updateNote.isPending) return;
    if (!progressNote.trim()) {
      setError("Vui lòng nhập nhận xét.");
      return;
    }
    setError(null);
    try {
      await updateNote.mutateAsync({
        registrationId: selected.registrationId,
        progressNote: progressNote.trim(),
        expectedUpdatedAt: selected.updatedAt,
      });
      message.success("Đã lưu nhận xét học viên.");
      resetModal();
    } catch (err) {
      setError(classServerMessage(err, "Không lưu được nhận xét. Vui lòng thử lại."));
      if (err?.response?.status === 409) void attendances.refetch();
    }
  }

  async function save(result) {
    if (!selected || modalMode !== "attendance" || record.isPending) return;

    if (result === "Absent" && isSessionOngoing) {
      setError("Chỉ được đánh dấu vắng sau khi buổi học kết thúc.");
      return;
    }

    if (result === "Verified" && !image && !selected.imageUrl) {
      setError("Vui lòng chụp ảnh học viên trước khi xác nhận có mặt.");
      return;
    }

    setError(null);

    try {
      await record.mutateAsync({
        registrationId: selected.registrationId,
        status: result,
        image: result === "Verified" ? image : null,
        expectedUpdatedAt: selected.updatedAt,
      });

      message.success(
        result === "Verified"
          ? "Đã xác nhận học viên có mặt."
          : "Đã đánh dấu học viên vắng mặt.",
      );

      resetModal();
    } catch (err) {
      setError(
        classServerMessage(err, "Không lưu được điểm danh. Vui lòng thử lại."),
      );

      if (err?.response?.status === 409) {
        void attendances.refetch();
      }
    }
  }

  return (
    <main className="class-attendance-page class-attendance-page--coach">
      <Button
        type="text"
        icon={<ArrowLeftOutlined />}
        onClick={() => navigate(`/coach/classes/${classId}`)}
      >
        Về chi tiết lớp
      </Button>

      <header className="class-attendance-header">
        <div>
          <small>GÓC HUẤN LUYỆN VIÊN</small>
          <h1>Điểm danh buổi học</h1>
          {classDetail.data?.name && <p>{classDetail.data.name}</p>}

          {startsAt && endsAt && (
            <p>
              {formatVietnamTime(startsAt)} –{" "}
              {formatVietnamTime(endsAt).slice(-5)} · Giờ Việt Nam
            </p>
          )}
        </div>
      </header>

      {classDetail.isError && <Alert type="error" showIcon title="Không tải được thông tin buổi học"
        description="Chưa thể kiểm tra quyền chỉnh sửa điểm danh. Vui lòng tải lại thông tin lớp."
        action={<Button onClick={() => classDetail.refetch()}>Thử lại</Button>} />}
      {classDetail.isSuccess && session && <Alert showIcon type={canRecordAttendance ? 'info' : 'warning'}
        title={canRecordAttendance ? 'Chụp ảnh học viên rồi xác nhận có mặt' : 'Hiện không thể chỉnh sửa điểm danh'}
        description={<>
          <p>{canRecordAttendance
            ? `Hạn chỉnh sửa: ${formatVietnamTime(new Date(Date.parse(endsAt) + 30 * 60_000).toISOString())}. Chỉ đánh dấu vắng sau khi buổi học kết thúc.`
            : classStatus !== 'Active' ? 'Điểm danh chỉ được chỉnh sửa khi lớp đang hoạt động.'
              : session.status !== 'Scheduled' ? 'Buổi học này đã hủy hoặc hoàn tất.' : 'Đã hết hạn chỉnh sửa: 30 phút sau giờ kết thúc buổi học.'}</p>
          <p>Nhận xét được mở sau giờ kết thúc buổi học, khi học viên đã có bản ghi điểm danh.</p>
        </>} />}

      <section
        className="class-attendance-panel"
        aria-label="Điểm danh của buổi học"
      >
        <div className="class-attendance-toolbar">
          <Select
            aria-label="Lọc trạng thái"
            value={status}
            onChange={(value) => {
              setStatus(value);
              setPageIndex(1);
            }}
            options={[
              { value: 'all', label: 'Tất cả học viên' },
              { value: 'NotMarked', label: 'Chưa điểm danh' },
              { value: 'Verified', label: 'Có mặt' },
              { value: 'Absent', label: 'Vắng mặt' },
            ]}
          />

          <Button
            icon={<ReloadOutlined spin={attendances.isFetching} />}
            disabled={attendances.isFetching}
            onClick={() => attendances.refetch()}
          >
            Làm mới
          </Button>
        </div>

        {attendances.isPending && <div className="class-attendance-loading"><Spin /> Đang tải học viên...</div>}

        {attendances.isError && (
          <Alert
            type="error"
            showIcon
            title="Không tải được danh sách học viên."
            action={<Button onClick={() => attendances.refetch()}>Thử lại</Button>}
          />
        )}

        {!attendances.isPending && !attendances.isError && !items.length && (
          <Empty description={status === 'all' ? 'Buổi học chưa có học viên để điểm danh.' : 'Không có học viên ở trạng thái này.'}>
            {status !== 'all' && <Button onClick={() => { setStatus('all'); setPageIndex(1) }}>Xem tất cả học viên</Button>}
          </Empty>
        )}

        <div className="class-attendance-list">
          {!attendances.isError && items.map((item) => (
            <article className="class-attendance-row" key={item.registrationId}>
              {item.imageUrl && (
                <Image
                  width={92}
                  height={68}
                  style={{ objectFit: "cover" }}
                  src={item.imageUrl}
                  alt={`Ảnh điểm danh của ${item.customerName}`}
                />
              )}

              <div className="class-attendance-row-main">
                <strong>{item.customerName}</strong>
                {item.progressNote && <span>Nhận xét: {item.progressNote}</span>}

                {item.submittedAt && (
                  <span>
                    Ghi nhận lúc {formatVietnamTime(item.submittedAt)}
                  </span>
                )}
              </div>

              <Tag color={attendanceStatus[item.status]?.color || "default"}>
                {attendanceStatus[item.status]?.label || item.status}
              </Tag>

              <div className="class-attendance-actions">
                <Button
                  icon={<CameraOutlined />}
                  disabled={!canRecordAttendance}
                  onClick={() => choose(item, "attendance")}
                >
                  {item.status === 'NotMarked' ? 'Điểm danh' : 'Sửa điểm danh'}
                </Button>
                <Button
                  icon={<EditOutlined />}
                  disabled={!(["Active", "Completed"].includes(classStatus)) || !item.attendanceId || !endsAt ||
                    Date.parse(endsAt) > now || !["Scheduled", "Completed"].includes(session?.status)}
                  onClick={() => choose(item, "note")}
                >
                  {item.progressNote ? "Sửa nhận xét" : "Nhận xét"}
                </Button>
              </div>
            </article>
          ))}
        </div>

        {(attendances.data?.totalCount || 0) > 10 && (
          <Pagination
            current={pageIndex}
            pageSize={10}
            total={attendances.data.totalCount}
            showSizeChanger={false}
            onChange={setPageIndex}
          />
        )}
      </section>

      <Modal
        rootClassName="class-attendance-action-modal"
        title={`${modalMode === "note" ? "Nhận xét" : "Điểm danh"}: ${selected?.customerName || ""}`}
        open={Boolean(selected)}
        onCancel={close}
        footer={modalMode === "note" ? (
          <>
            <Button onClick={close}>Đóng</Button>
            <Button
              type="primary"
              loading={updateNote.isPending}
              disabled={!canEditNote || !progressNote.trim() || progressNote.length > 2000}
              onClick={saveNote}
            >
              Lưu nhận xét
            </Button>
          </>
        ) : (
          <>
            <Button onClick={close}>Đóng</Button>
            <Button
              danger
              loading={record.isPending}
              disabled={isSessionOngoing || !canRecordAttendance}
              onClick={() => save("Absent")}
            >
              Đánh dấu vắng
            </Button>
            <Button
              type="primary"
              loading={record.isPending}
              disabled={!canRecordAttendance || (!image && !selected?.imageUrl)}
              onClick={() => save("Verified")}
            >
              Xác nhận có mặt
            </Button>
          </>
        )}
      >
        {modalMode === "note" ? (
          <>
            <label htmlFor="class-progress-note">Nhận xét riêng cho học viên sau buổi học</label>
            <Input.TextArea
              id="class-progress-note"
              value={progressNote}
              onChange={(event) => {
                setProgressNote(event.target.value);
                setError(null);
              }}
              maxLength={2000}
              showCount
              rows={4}
              status={error && !progressNote.trim() ? "error" : undefined}
              aria-invalid={Boolean(error && !progressNote.trim())}
              disabled={updateNote.isPending}
              placeholder="Ví dụ: Đã tập thở dưới nước; buổi sau luyện nổi."
            />
          </>
        ) : (
          <>
            <p>
              1. Chụp ảnh rõ học viên đang có mặt. 2. Kiểm tra ảnh rồi bấm “Xác nhận có mặt”.
            </p>
            <p>Chỉ đánh dấu vắng sau giờ kết thúc buổi học. Bạn có thể sửa điểm danh trong vòng 30 phút sau giờ kết thúc, khi lớp còn hoạt động.</p>
            <Button
              icon={<CameraOutlined />}
              disabled={record.isPending}
              onClick={() => setCameraOpen(true)}
            >
              Chụp ảnh học viên
            </Button>
            {image && <p>Ảnh mới: {image.name}</p>}
            {image && imagePreview && (
              <Image width={160} src={imagePreview} alt="Ảnh mới chuẩn bị xác nhận" />
            )}
            {!image && selected?.imageUrl && (
              <Image width={160} src={selected.imageUrl} alt="Ảnh điểm danh hiện tại" />
            )}
          </>
        )}

        {error && <Alert type="error" showIcon title={error} />}
      </Modal>

      {cameraOpen && (
        <CameraCaptureModal
          open={cameraOpen}
          onClose={() => setCameraOpen(false)}
          mobileClassName="class-attendance-camera"
          onCapture={(file) => {
            if (
              !["image/jpeg", "image/png"].includes(file.type) ||
              file.size > 5 * 1024 * 1024
            ) {
              throw new Error("Ảnh phải là JPG/PNG tối đa 5 MB.");
            }

            handleImageChange(file);
            setCameraOpen(false);
          }}
          title="Chụp ảnh học viên"
          maxPhotos={1}
          currentCount={0}
          captureHint="Chụp rõ học viên đang có mặt tại lớp"
        />
      )}
    </main>
  );
}
