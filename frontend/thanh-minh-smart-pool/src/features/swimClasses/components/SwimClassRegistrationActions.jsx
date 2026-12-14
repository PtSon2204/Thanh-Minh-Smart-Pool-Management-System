import { useState } from 'react'
import { Alert, Button, Modal, Spin, message } from 'antd'
import { CheckSquareOutlined, ReloadOutlined, StopOutlined, UserAddOutlined } from '@ant-design/icons'
import { useNavigate } from 'react-router-dom'
import { classAvailability } from '../utils/classAvailability'
import { classServerMessage } from '../utils/classDisplay'
import { formatVietnamTime } from '../utils/classSchedule'
import { useCancelMyClassRegistration, useRegisterForClass } from '../hooks/useClassRegistration'

export default function SwimClassRegistrationActions({ swimClass, userId, now, registrationQuery, onRefresh, onViewSchedule, accessMode = 'customer' }) {
  const navigate = useNavigate()
  const [submitError, setSubmitError] = useState(null)
  const register = useRegisterForClass(swimClass.id)
  const cancelRegistration = useCancelMyClassRegistration()
  const isCustomer = accessMode === 'customer'
  const registration = isCustomer ? registrationQuery.data : null
  const availability = classAvailability(swimClass, now)
  const remaining = Math.max(0, swimClass.capacity - swimClass.confirmedStudentCount)
  const canRegister = isCustomer && availability.kind === 'open' &&
    swimClass.createdByUserId !== userId &&
    !(swimClass.sessions || []).some(session =>
      session.status === 'Scheduled' && session.coachUserId === userId)
  const unavailableText = availability.kind === 'open' && !canRegister
    ? 'Bạn đang phụ trách lớp hoặc buổi học trong lớp này nên không thể đăng ký làm học viên.' : availability.text
  const confirmed = registration?.registrationStatus === 'Confirmed'
  const pending = registration?.registrationStatus === 'PendingApproval'
  const rejected = registration?.registrationStatus === 'Rejected'
  const cancelled = registration?.registrationStatus === 'Cancelled'
  const canViewAttendance = ['Registering', 'Active', 'Inactive', 'Completed'].includes(swimClass.status)
  const canSelfCancel = ['Registering', 'Active'].includes(swimClass.status) && confirmed && !(swimClass.sessions || []).some(session =>
    session.status === 'Scheduled' && Date.parse(session.startsAt) <= now)
  const scheduleButton = <Button onClick={onViewSchedule} href={onViewSchedule ? undefined : '#class-schedule'}>Xem lịch học</Button>
  const registrationHint = availability.kind === 'upcoming'
    ? `Mở đăng ký từ ${formatVietnamTime(swimClass.registrationStartAt)} (giờ Việt Nam).` : unavailableText

  function openAttendance() {
    navigate(`/lop-hoc-cua-toi/${swimClass.id}/diem-danh`,
      { state: { className: swimClass.name } })
  }

  function confirmCancel() {
    Modal.confirm({
      title: pending ? `Rút yêu cầu tham gia lớp ${swimClass.name}?` : `Hủy đăng ký lớp ${swimClass.name}?`,
      content: pending
        ? 'Huấn luyện viên sẽ không thể duyệt yêu cầu này sau khi bạn rút.'
        : 'Sau khi hủy, bạn sẽ không còn giữ chỗ trong lớp. Bạn có thể gửi yêu cầu lại nếu lớp vẫn nhận đăng ký và còn chỗ.',
      okText: pending ? 'Rút yêu cầu' : 'Xác nhận hủy',
      okType: 'danger',
      cancelText: 'Giữ đăng ký',
      onOk: async () => {
        try {
          await cancelRegistration.mutateAsync(swimClass.id)
          message.success(pending ? 'Đã rút yêu cầu tham gia lớp.' : 'Đã hủy đăng ký lớp.')
          onRefresh()
        } catch (error) {
          message.error(classServerMessage(error, 'Không thể hủy đăng ký. Vui lòng thử lại.'))
          void registrationQuery.refetch()
          onRefresh()
        }
      },
    })
  }

  async function submit() {
    if (!canRegister || register.isPending || cancelRegistration.isPending) return
    setSubmitError(null)
    try {
      await register.mutateAsync()
      message.success('Đã gửi yêu cầu tham gia lớp. Vui lòng chờ huấn luyện viên duyệt.')
    } catch (error) {
      setSubmitError(classServerMessage(error, 'Không thể đăng ký lớp. Vui lòng thử lại.'))
      if (error?.response?.status === 409) {
        void registrationQuery.refetch()
        onRefresh()
      }
    }
  }

  return <section id="class-registration" className={`swim-class-detail-panel swim-class-registration-panel${confirmed ? ' swim-class-registration-panel--enrolled' : ''}`}
    aria-label="Đăng ký tham gia lớp" aria-busy={isCustomer && (registrationQuery.isPending || register.isPending || cancelRegistration.isPending)}>
    <div className="swim-class-registration-heading"><UserAddOutlined aria-hidden="true" /><h2>{registration ? 'Đăng ký của bạn' : 'Tham gia lớp học'}</h2></div>

    {isCustomer && registrationQuery.isPending && <div className="swim-class-registration-loading"><Spin /> Đang kiểm tra đăng ký của bạn...</div>}
    {isCustomer && registrationQuery.isError && <Alert type="error" showIcon title="Không tải được trạng thái đăng ký"
      description="Vui lòng thử lại trước khi gửi yêu cầu để tránh đăng ký trùng."
      action={<Button icon={<ReloadOutlined aria-hidden="true" />} loading={registrationQuery.isFetching} onClick={() => registrationQuery.refetch()}>Thử lại</Button>} />}

    {(!isCustomer || registrationQuery.isSuccess) && <>
      {!confirmed && swimClass.status === 'Registering' && <dl className="swim-class-registration-facts">
        <div><dt>Chỗ còn lại</dt><dd>{remaining} / {swimClass.capacity} chỗ</dd></div>
        <div><dt>Hạn đăng ký</dt><dd>{formatVietnamTime(swimClass.registrationEndAt)}<small>Giờ Việt Nam (UTC+7)</small></dd></div>
      </dl>}

      {!isCustomer ? <>
        <p>{availability.kind === 'upcoming' ? registrationHint : availability.text}</p>
        {accessMode === 'guest' ? <>
          <p>{availability.kind === 'open' ? 'Đăng nhập để gửi yêu cầu. Chỗ học được xác nhận khi huấn luyện viên duyệt.' : 'Đăng nhập để xem tình trạng đăng ký của bạn với lớp này.'}</p>
          <div className="swim-class-registration-actions">
            <Button type="primary" size="large" onClick={() => navigate('/dang-nhap', { state: { returnTo: `/lop-hoc/${swimClass.id}` } })}>{availability.kind === 'open' ? 'Đăng nhập để đăng ký' : 'Đăng nhập'}</Button>
            {scheduleButton}
          </div>
        </> : <>
          <p>{accessMode === 'coach' ? 'Bạn phụ trách lớp này. Chọn “Quản lý lớp” ở đầu trang để quản lý học viên và lịch học.' : 'Chỉ tài khoản có vai trò học viên mới có thể gửi yêu cầu tham gia lớp.'}</p>
          {scheduleButton}
        </>}
      </> : confirmed ? <>
        <Alert type="success" showIcon title="Bạn đã được chấp nhận vào lớp" description={swimClass.status === 'Completed'
          ? 'Lớp đã kết thúc. Bạn có thể xem lại điểm danh và nhận xét sau từng buổi.'
          : swimClass.status === 'Inactive' ? 'Lớp đã ngừng hoạt động. Bạn có thể xem lại kết quả học tập.'
            : 'Bạn đã có chỗ trong lớp. Theo dõi lịch học, điểm danh và nhận xét sau từng buổi.'} />
        <div className="swim-class-registration-actions">
          {canViewAttendance && <Button type="primary" size="large" icon={<CheckSquareOutlined aria-hidden="true" />} onClick={openAttendance}>Kết quả điểm danh</Button>}
          {scheduleButton}
        </div>
        {canSelfCancel ? <div className="swim-class-registration-secondary">
          <Button type="text" danger icon={<StopOutlined aria-hidden="true" />} loading={cancelRegistration.isPending} onClick={confirmCancel}>Hủy đăng ký</Button>
        </div> : ['Registering', 'Active'].includes(swimClass.status) && <p className="swim-class-registration-note">Đã qua hạn tự hủy; vui lòng liên hệ huấn luyện viên nếu cần hỗ trợ.</p>}
      </> : pending ? <>
        <Alert type="info" showIcon title="Yêu cầu đang chờ huấn luyện viên duyệt" description={['Registering', 'Active'].includes(swimClass.status)
          ? 'Yêu cầu chưa giữ chỗ. Bạn sẽ nhận thông báo khi huấn luyện viên xử lý.' : `Yêu cầu chưa được duyệt. ${availability.text}`} />
        <div className="swim-class-registration-actions">{scheduleButton}</div>
        {['Registering', 'Active'].includes(swimClass.status) && <div className="swim-class-registration-secondary">
          <Button type="text" danger icon={<StopOutlined aria-hidden="true" />} loading={cancelRegistration.isPending} onClick={confirmCancel}>Rút yêu cầu</Button>
        </div>}
      </> : <>
        {(rejected || cancelled) && <Alert type="warning" showIcon title={rejected ? 'Yêu cầu đã bị từ chối' : 'Đăng ký trước đã bị hủy'}
          description={rejected && registration.reviewNote ? `Lý do: ${registration.reviewNote}`
            : cancelled && registration.cancelReason ? `Lý do: ${registration.cancelReason}` : 'Bạn có thể gửi lại yêu cầu khi lớp còn nhận đăng ký và còn chỗ.'} />}
        <p>{canRegister ? 'Kiểm tra lịch học trước khi gửi yêu cầu. Bạn chỉ có chỗ sau khi huấn luyện viên chấp nhận.' : registrationHint}</p>
        <div className="swim-class-registration-actions">
          <Button type="primary" size="large" icon={<UserAddOutlined aria-hidden="true" />} disabled={!canRegister || cancelRegistration.isPending}
            loading={register.isPending} onClick={submit}>{rejected || cancelled ? 'Gửi lại yêu cầu' : 'Gửi yêu cầu tham gia'}</Button>
          {scheduleButton}
        </div>
      </>}
      {isCustomer && !confirmed && !pending && submitError && <Alert className="swim-class-registration-error" type="error" showIcon title={submitError} />}
    </>}
  </section>
}
