import { useEffect, useState } from "react";
import {
  Alert,
  Button,
  ConfigProvider,
  Empty,
  Modal,
  Pagination,
  Segmented,
  Spin,
  Tag,
  message,
} from "antd";
import {
  CalendarOutlined,
  CheckSquareOutlined,
  ClockCircleOutlined,
  ReloadOutlined,
  RightOutlined,
  StopOutlined,
  UnorderedListOutlined,
  UserAddOutlined,
  UserOutlined,
} from "@ant-design/icons";
import { useNavigate } from "react-router-dom";
import { useAuthStore } from "../../auth/store/authStore";
import { formatVietnamTime } from "../utils/classSchedule";
import { useMySwimClasses } from "../hooks/useMySwimClasses";
import { useCancelMyClassRegistration, useResubmitClassRegistration } from "../hooks/useClassRegistration";
import { classServerMessage } from "../utils/classDisplay";
import SwimClassStatusTag from "./SwimClassStatusTag";
import "../styles/mySwimClasses.css";

const filters = [
  { label: "Tất cả", value: "all" },
  { label: "Chờ duyệt", value: "PendingApproval" },
  { label: "Đã chấp nhận", value: "Confirmed" },
  { label: "Bị từ chối", value: "Rejected" },
  { label: "Đã hủy", value: "Cancelled" },
];

function registrationState(item) {
  if (item.registrationStatus === "PendingApproval")
    return { text: "Chờ duyệt", color: "processing" };
  if (item.registrationStatus === "Confirmed")
    return { text: "Đã được chấp nhận", color: "success" };
  if (item.registrationStatus === "Rejected")
    return { text: "Bị từ chối", color: "error" };
  if (item.registrationStatus === "Cancelled")
    return { text: "Đã hủy", color: "default" };
  return { text: item.registrationStatus, color: "default" };
}

export default function MySwimClassesView() {
  const userId = useAuthStore((state) => state.session?.id);
  const navigate = useNavigate();
  const [status, setStatus] = useState("all");
  const [pageIndex, setPageIndex] = useState(1);
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 60_000);
    return () => clearInterval(timer);
  }, []);
  const params = {
    pageIndex,
    pageSize: 9,
    ...(status !== "all" ? { status } : {}),
  };
  const classes = useMySwimClasses(params, userId);
  const cancelRegistration = useCancelMyClassRegistration();
  const resubmitRegistration = useResubmitClassRegistration();
  const items = classes.data?.items || [];
  const upcoming = items
    .filter(
      (item) =>
        item.registrationStatus === "Confirmed" &&
        ["Registering", "Active"].includes(item.classStatus) &&
        item.nextSessionAt &&
        new Date(item.nextSessionAt).getTime() > now,
    )
    .sort(
      (left, right) =>
        new Date(left.nextSessionAt) - new Date(right.nextSessionAt),
    )[0];
  function openClass(item) {
    navigate(`/lop-hoc/${item.classId}`, { state: { fromMyClasses: true } });
  }
  function openAttendance(item) {
    navigate(`/lop-hoc-cua-toi/${item.classId}/diem-danh`,
      { state: { className: item.className } });
  }

  function confirmCancel(item) {
    const pending = item.registrationStatus === 'PendingApproval';
    Modal.confirm({
      title: pending ? `Rút yêu cầu tham gia lớp ${item.className}?` : `Hủy đăng ký lớp ${item.className}?`,
      content: pending
        ? 'Huấn luyện viên sẽ không thể duyệt yêu cầu này sau khi bạn rút. Bạn có thể gửi lại khi lớp còn nhận đăng ký.'
        : 'Sau khi hủy, bạn sẽ không còn giữ chỗ trong lớp. Bạn có thể gửi yêu cầu lại nếu lớp vẫn nhận đăng ký và còn chỗ.',
      okText: pending ? 'Rút yêu cầu' : 'Xác nhận hủy',
      okType: 'danger',
      cancelText: 'Giữ đăng ký',
      onOk: async () => {
        try {
          await cancelRegistration.mutateAsync(item.classId);
          message.success(pending ? 'Đã rút yêu cầu tham gia lớp.' : 'Đã hủy đăng ký lớp.');
        } catch (error) {
          message.error(classServerMessage(error, 'Không thể hủy đăng ký. Vui lòng thử lại.'));
          void classes.refetch();
        }
      },
    });
  }

  async function resubmit(item) {
    try {
      await resubmitRegistration.mutateAsync(item.classId);
      message.success('Đã gửi lại yêu cầu. Vui lòng chờ huấn luyện viên duyệt.');
    } catch (error) {
      message.error(classServerMessage(error, 'Không gửi lại được yêu cầu. Vui lòng thử lại.'));
      void classes.refetch();
    }
  }

  return (
    <ConfigProvider
      theme={{
        token: {
          colorPrimary: "#0077b6",
          colorInfo: "#0077b6",
          borderRadius: 8,
        },
      }}
    >
      <main className="my-swim-classes-page">
        <header className="my-swim-classes-header">
          <div className="my-swim-classes-title">
            <span className="my-swim-classes-icon">
              <CalendarOutlined />
            </span>
            <div>
              <small>GÓC HỌC VIÊN</small>
              <h1>Lớp học của tôi</h1>
              <p>Lịch học và tình trạng đăng ký của bạn ở một nơi.</p>
            </div>
          </div>
          <Button onClick={() => navigate("/lop-hoc")}>Tìm lớp mới</Button>
        </header>

        {!classes.isPending &&
          !classes.isError &&
          status === "all" &&
          upcoming && (
            <section
              className="my-swim-classes-overview"
              aria-label="Tổng quan học tập"
            >
              {upcoming && (
                <div className="my-swim-classes-next">
                  <span className="my-swim-classes-overview-label">
                    <ClockCircleOutlined /> BUỔI GẦN NHẤT TRÊN TRANG
                  </span>
                  <strong>{formatVietnamTime(upcoming.nextSessionAt)}</strong>
                  <p>
                    {upcoming.className} · Huấn luyện viên{" "}
                    {upcoming.coachName || "chưa cập nhật"}
                  </p>
                  <Button type="primary" onClick={() => openClass(upcoming)}>
                    Xem lịch lớp <RightOutlined />
                  </Button>
                </div>
              )}
            </section>
          )}

        <section
          className="my-swim-classes-panel"
          aria-label="Danh sách lớp của tôi"
        >
          <p className="my-swim-classes-filter-label">Lọc theo tình trạng đăng ký của bạn</p>
          <div className="my-swim-classes-toolbar">
            <div className="my-swim-classes-filter-scroll">
              <Segmented
                aria-label="Lọc theo trạng thái đăng ký"
                options={filters}
                value={status}
                onChange={(value) => {
                  setStatus(value);
                  setPageIndex(1);
                }}
              />
            </div>
            <Button
              type="text"
              icon={<ReloadOutlined spin={classes.isFetching} />}
              disabled={classes.isFetching}
              onClick={() => classes.refetch()}
            >
              Làm mới
            </Button>
          </div>

          {classes.isPending && (
            <div className="my-swim-classes-loading">
              <Spin size="large" /> Đang tải lớp học của bạn...
            </div>
          )}
          {classes.isError && (
            <Alert
              type="error"
              showIcon
              title="Không tải được lớp học của bạn"
              action={
                <Button onClick={() => classes.refetch()}>Thử lại</Button>
              }
            />
          )}
          {!classes.isPending && !classes.isError && items.length === 0 && (
            <Empty
              image={Empty.PRESENTED_IMAGE_SIMPLE}
              description={
                status === "all"
                  ? "Bạn chưa đăng ký lớp học nào."
                  : "Không có lớp ở trạng thái này."
              }
            >
              {status !== "all" && <Button onClick={() => { setStatus('all'); setPageIndex(1); }}>Xem tất cả đăng ký</Button>}
              {status === "all" && (
                <Button type="primary" onClick={() => navigate("/lop-hoc")}>
                  Xem lớp đang mở
                </Button>
              )}
            </Empty>
          )}
          {!classes.isPending && !classes.isError && items.length > 0 && (
            <>
              <div className="my-swim-classes-grid">
                {items.map((item) => {
                  const state = registrationState(item);
                  const canOpen = ['Registering', 'Active', 'Inactive', 'Completed'].includes(item.classStatus);
                  return (
                    <article
                      className="my-swim-class-card"
                      key={item.registrationId}
                    >
                      <div className="my-swim-class-card-top">
                        <div><span>Đăng ký của bạn</span><Tag color={state.color}>{state.text}</Tag></div>
                        <div><span>Trạng thái lớp</span><SwimClassStatusTag status={item.classStatus} /></div>
                      </div>
                      <h2>{item.className}</h2>
                      <p className="my-swim-class-guidance">
                        {item.registrationStatus === 'PendingApproval' ? 'Yêu cầu chưa giữ chỗ. Bạn sẽ nhận thông báo khi huấn luyện viên duyệt.'
                          : item.registrationStatus === 'Confirmed' ? 'Bạn đã có chỗ trong lớp. Xem lịch để chuẩn bị cho buổi học.'
                          : item.registrationStatus === 'Rejected' ? 'Xem lý do từ chối bên dưới. Bạn có thể gửi lại khi lớp còn nhận đăng ký.'
                          : 'Đăng ký này đã hủy. Mở chi tiết lớp để kiểm tra khả năng đăng ký lại.'}
                      </p>
                      <div className="my-swim-class-next-session">
                        <span>
                          <CalendarOutlined /> Buổi tiếp theo của lớp
                        </span>
                        <strong>
                          {item.nextSessionAt
                            ? formatVietnamTime(item.nextSessionAt)
                            : "Chưa có buổi sắp tới"}
                        </strong>
                      </div>
                      <dl>
                        <div>
                          <dt>
                            <UserOutlined /> Huấn luyện viên
                          </dt>
                          <dd>{item.coachName || "Chưa cập nhật"}</dd>
                        </div>
                        <div>
                          <dt>
                            <UnorderedListOutlined /> Tổng số buổi
                          </dt>
                          <dd>{item.sessionCount} buổi</dd>
                        </div>
                      </dl>
                      <p className="my-swim-class-registered-at">
                        Gửi yêu cầu lúc {formatVietnamTime(item.registeredAt)}
                      </p>
                      {item.registrationStatus === 'Rejected' && item.reviewNote &&
                        <p className="my-swim-class-registered-at">Lý do từ chối: {item.reviewNote}</p>}
                      {item.registrationStatus === 'Cancelled' && item.cancelReason &&
                        <p className="my-swim-class-registered-at">Lý do hủy: {item.cancelReason}</p>}
                      <div className="my-swim-class-card-actions">
                        {canOpen ? (
                          <Button
                            type="primary"
                            icon={<RightOutlined />}
                            onClick={() => openClass(item)}
                          >
                            Xem lịch & chi tiết
                          </Button>
                        ) : (
                          <span>Chi tiết lớp hiện không khả dụng.</span>
                        )}
                        {canOpen && item.registrationStatus === 'Confirmed' &&
                          <Button icon={<CheckSquareOutlined />} onClick={() => openAttendance(item)}>Kết quả điểm danh</Button>}
                        {item.registrationStatus === 'Confirmed' && item.canSelfCancel && (
                          <Button type="text" danger icon={<StopOutlined />} loading={cancelRegistration.isPending && cancelRegistration.variables === item.classId}
                            onClick={() => confirmCancel(item)}>
                            Hủy đăng ký
                          </Button>
                        )}
                        {item.registrationStatus === 'PendingApproval' && item.canSelfCancel && (
                          <Button type="text" danger icon={<StopOutlined />} loading={cancelRegistration.isPending && cancelRegistration.variables === item.classId}
                            onClick={() => confirmCancel(item)}>Rút yêu cầu</Button>
                        )}
                        {item.registrationStatus === 'Rejected' && item.canRequestAgain && (
                          <Button type="primary" icon={<UserAddOutlined />}
                            loading={resubmitRegistration.isPending && resubmitRegistration.variables === item.classId}
                            disabled={resubmitRegistration.isPending || cancelRegistration.isPending}
                            onClick={() => resubmit(item)}>Gửi lại yêu cầu</Button>
                        )}
                        {item.registrationStatus === 'Confirmed' && !item.canSelfCancel && ['Registering', 'Active'].includes(item.classStatus) && (
                          <span className="my-swim-class-action-note">Đã qua hạn tự hủy; vui lòng liên hệ huấn luyện viên.</span>
                        )}
                      </div>
                    </article>
                  );
                })}
              </div>
              <Pagination
                className="my-swim-classes-pagination"
                current={pageIndex}
                pageSize={params.pageSize}
                total={classes.data?.totalCount || 0}
                showSizeChanger={false}
                onChange={setPageIndex}
                showTotal={(total) => `${total.toLocaleString("vi-VN")} lớp`}
              />
            </>
          )}
        </section>
      </main>
    </ConfigProvider>
  );
}
