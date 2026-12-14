import { useEffect, useRef, useState } from 'react'
import { Alert, Button, ConfigProvider, Dropdown, Modal, Spin, Tabs, Tooltip, message } from 'antd'
import { ArrowLeftOutlined, BookOutlined, CalendarOutlined, CheckCircleOutlined, EditOutlined, MoreOutlined, ReloadOutlined, SettingOutlined, StopOutlined, TeamOutlined } from '@ant-design/icons'
import { useLocation, useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { useQueryClient } from '@tanstack/react-query'
import { useAuthStore } from '../../auth/store/authStore'
import { hasSessionRole } from '../../auth/utils/sessionRoles'
import { useSwimClassDetail } from '../hooks/useSwimClasses'
import { useClassRegistrations, useMyClassRegistration } from '../hooks/useClassRegistration'
import { swimClassService } from '../services/swimClassService'
import { invalidateClassQueries } from '../hooks/classQueryRefresh'
import SwimClassStatusTag from './SwimClassStatusTag'
import SwimClassDetailSummary from './SwimClassDetailSummary'
import SwimClassSessionSchedule from './SwimClassSessionSchedule'
import SwimClassDraftActions from './SwimClassDraftActions'
import ClassDraftSchedulePage from './ClassDraftSchedulePage'
import SwimClassEditModal from './SwimClassEditModal'
import SwimClassSessionEditModal from './SwimClassSessionEditModal'
import SwimClassCancelModal from './SwimClassCancelModal'
import SwimClassRegistrationActions from './SwimClassRegistrationActions'
import SwimClassStudents from './SwimClassStudents'
import '../styles/swimClassManagement.css'
import '../styles/swimClassDetail.css'

export default function SwimClassDetailView() {
  const { classId } = useParams()
  const navigate = useNavigate()
  const location = useLocation()
  const [searchParams, setSearchParams] = useSearchParams()
  const customerContentRef = useRef(null)
  const queryClient = useQueryClient()
  const session = useAuthStore(state => state.session)
  const role = location.pathname.startsWith('/coach/classes') ? 'COACH' : 'CUSTOMER'
  const isCustomer = Boolean(session?.id && hasSessionRole(session, 'CUSTOMER'))
  const scope = role === 'COACH' ? 'coach' : isCustomer ? 'customer' : 'public'
  const fromMyClasses = role === 'CUSTOMER' && location.state?.fromMyClasses === true
  const backPath = role === 'COACH' ? '/coach/classes'
    : (fromMyClasses ? '/lop-hoc-cua-toi' : '/lop-hoc')
  const detail = useSwimClassDetail(classId, session?.id, scope)
  const registrationQuery = useMyClassRegistration(classId, role === 'CUSTOMER' && isCustomer ? session.id : undefined)
  const [now, setNow] = useState(() => Date.now())
  const [editingClass, setEditingClass] = useState(false)
  const [editingSession, setEditingSession] = useState(null)
  const [cancellingSession, setCancellingSession] = useState(null)
  const [deactivating, setDeactivating] = useState(false)

  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 60_000)
    return () => clearInterval(timer)
  }, [])

  const swimClass = detail.data
  const hasRemainingSession = (swimClass?.sessions || []).some(item =>
    item.status === 'Scheduled' && Date.parse(item.endsAt) > now)
  const showRegistrationInfo = scope === 'public' || role !== 'CUSTOMER' || (registrationQuery.isSuccess && registrationQuery.data?.registrationStatus !== 'Confirmed')
  const isOwner = role === 'COACH' && swimClass?.createdByUserId === session?.id
  const canOpenCoachView = role === 'CUSTOMER' && hasSessionRole(session, 'COACH') && swimClass?.createdByUserId === session?.id
  const notFound = detail.error?.response?.status === 404
  const forbidden = detail.error?.response?.status === 403
  const canManage = isOwner && ['Registering', 'Active'].includes(swimClass?.status)
  const pendingRequests = useClassRegistrations(classId, { pageIndex: 1, pageSize: 1, status: 'PendingApproval' }, canManage && !detail.isError)
  const selectedTab = searchParams.get('tab')
  const coachTab = selectedTab === 'information' || (selectedTab === 'students' && isOwner) ? selectedTab : 'schedule'
  const sessionCount = (swimClass?.sessions || []).filter(item => item.status !== 'Cancelled').length
  const customerTab = selectedTab === 'information' ? 'information' : 'schedule'
  const isEnrolled = role === 'CUSTOMER' && isCustomer && registrationQuery.isSuccess && registrationQuery.data?.registrationStatus === 'Confirmed'

  function changeDetailTab(tab) {
    setSearchParams(previous => {
      const next = new URLSearchParams(previous)
      next.set('tab', tab)
      return next
    }, { state: location.state })
  }

  function openAttendance(item) {
    navigate(`/coach/classes/${swimClass.id}/sessions/${item.id}/attendances`,
      { state: { startsAt: item.startsAt, endsAt: item.endsAt, classStatus: swimClass.status } })
  }

  function showCustomerSchedule() {
    changeDetailTab('schedule')
    customerContentRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' })
  }

  function confirmComplete() {
    Modal.confirm({
      title: 'Kết thúc lớp học?',
      content: 'Sau khi kết thúc, bạn không thể sửa điểm danh hoặc thông tin lớp. Bạn vẫn có thể sửa nhận xét học viên.',
      okText: 'Kết thúc lớp', cancelText: 'Quay lại',
      onOk: async () => {
        try { await swimClassService.completeClass(swimClass.id); message.success('Đã kết thúc lớp.'); await invalidateClassQueries(queryClient) }
        catch (error) { message.error(error?.response?.data?.message || 'Không thể kết thúc lớp.') }
      },
    })
  }

  if (isOwner && swimClass.status === 'Draft' && !detail.isError) {
    return <>
      <ClassDraftSchedulePage draft={swimClass} onReload={() => detail.refetch()}
        onEditClass={() => setEditingClass(true)} viewHref="/coach/classes" viewLabel="Danh sách lớp" />
      {editingClass && <SwimClassEditModal swimClass={swimClass} open
        onClose={() => setEditingClass(false)} onReload={() => detail.refetch()} />}
    </>
  }

  return <ConfigProvider theme={{ token: { colorPrimary: '#0077b6', colorInfo: '#0077b6', borderRadius: 8 } }}>
    <div className={`swim-class-detail-page${role === 'CUSTOMER' ? ' swim-class-detail-page--customer' : ' swim-class-detail-page--coach'}`}>
      <Button className="swim-class-detail-back" type="text" icon={<ArrowLeftOutlined />} onClick={() => navigate(backPath)}>{fromMyClasses ? 'Lớp học của tôi' : 'Danh sách lớp'}</Button>

      {detail.isPending && <div className="swim-class-detail-loading"><Spin size="large" tip="Đang tải lớp học..." /></div>}

      {detail.isError && <div className="swim-class-detail-panel"><Alert type={notFound ? 'warning' : 'error'} showIcon
        title={notFound ? 'Lớp không tồn tại hoặc không còn khả dụng với tài khoản của bạn.'
          : forbidden ? 'Bạn không có quyền xem lớp này.' : 'Không thể tải thông tin lớp học.'}
        description={notFound ? 'Lớp có thể đã ngừng hoạt động hoặc quyền xem của bạn đã thay đổi.' : undefined}
        action={!notFound && !forbidden ? <Button icon={<ReloadOutlined />} onClick={() => detail.refetch()}>Thử lại</Button> : undefined} /></div>}

      {swimClass && !detail.isError && <>
        <header className="swim-class-detail-header">
          <div className="swim-class-detail-heading"><span className="swim-class-detail-icon"><BookOutlined /></span><div><small>{role === 'COACH' ? 'LỚP DẠY CỦA TÔI' : isEnrolled ? 'LỚP HỌC CỦA BẠN' : 'KHÁM PHÁ LỚP HỌC BƠI'}</small><h1>{swimClass.name}</h1>
            {role === 'COACH' ? <SwimClassStatusTag status={swimClass.status} />
              : <div className="swim-class-customer-class-status"><span>Trạng thái lớp</span><SwimClassStatusTag status={swimClass.status} /></div>}
          </div></div>
          <div className="swim-class-detail-header-actions">
            {canOpenCoachView && <Button icon={<SettingOutlined />} onClick={() => navigate(`/coach/classes/${swimClass.id}`)}>Quản lý lớp</Button>}
            {role === 'CUSTOMER' && isCustomer && !fromMyClasses && <Button icon={<CalendarOutlined aria-hidden="true" />} onClick={() => navigate('/lop-hoc-cua-toi')}>Lớp học của tôi</Button>}
            {isOwner && swimClass.status === 'Active' && <Tooltip title={swimClass.canComplete ? undefined
              : 'Cần hoàn tất các buổi học, điểm danh đầy đủ và xử lý hết yêu cầu tham gia đang chờ trước khi kết thúc lớp.'}>
              <span tabIndex={swimClass.canComplete ? undefined : 0}>
                <Button type="primary" icon={<CheckCircleOutlined aria-hidden="true" />} disabled={!swimClass.canComplete} onClick={confirmComplete}>Kết thúc lớp</Button>
              </span>
            </Tooltip>}
            {isOwner && ['Draft', 'Registering', 'Active'].includes(swimClass.status) && hasRemainingSession &&
              <Dropdown trigger={['click']} menu={{ items: [
                { key: 'stop', label: 'Ngừng lớp', danger: true, icon: <StopOutlined />, onClick: () => setDeactivating(true) },
              ] }}><Button icon={<MoreOutlined aria-hidden="true" />}>Quản lý trạng thái lớp</Button></Dropdown>}
          </div>
        </header>
        {role === 'COACH' ? <>
          <dl className="swim-class-coach-overview" aria-label="Tóm tắt lớp học">
            <div><dt>Học viên đã nhận</dt><dd>{swimClass.confirmedStudentCount}<small> / {swimClass.capacity}</small></dd></div>
            <div><dt>Tổng buổi học</dt><dd>{sessionCount}<small> buổi</small></dd></div>
            <div><dt>Học phí</dt><dd>{Number(swimClass.fee).toLocaleString('vi-VN')}<small> đ</small></dd></div>
          </dl>
          {swimClass.status === 'Inactive' && swimClass.inactiveReason &&
            <Alert type="warning" showIcon title="Lớp đã ngừng hoạt động" description={`Lý do: ${swimClass.inactiveReason}`} />}
          <Tabs className="swim-class-coach-tabs" activeKey={coachTab} onChange={changeDetailTab} items={[
            { key: 'schedule', label: 'Lịch học & điểm danh', icon: <CalendarOutlined aria-hidden="true" />, children:
              <SwimClassSessionSchedule key={swimClass.id} sessions={swimClass.sessions || []} now={now} classStatus={swimClass.status}
                attendanceCoachUserId={session?.id} onViewAttendance={openAttendance}
                actions={canManage ? <SwimClassDraftActions swimClass={swimClass} /> : undefined}
                onEditSession={canManage ? setEditingSession : undefined}
                onCancelSession={canManage ? setCancellingSession : undefined} /> },
            ...(isOwner ? [{ key: 'students', label: <span className="swim-class-coach-tab-label">Học viên
              {pendingRequests.isSuccess && pendingRequests.data.totalCount > 0 && <span className="swim-class-coach-pending-count" aria-label={`${pendingRequests.data.totalCount} yêu cầu chờ duyệt`}>{pendingRequests.data.totalCount} chờ</span>}
            </span>, icon: <TeamOutlined aria-hidden="true" />, children:
              <SwimClassStudents key={swimClass.id} classId={swimClass.id} sessions={swimClass.sessions} readOnly={!canManage} /> }] : []),
            { key: 'information', label: 'Thông tin lớp', icon: <BookOutlined aria-hidden="true" />, children: <div className="swim-class-coach-information">
              {canManage && <div className="swim-class-coach-information-actions"><Button icon={<EditOutlined aria-hidden="true" />} onClick={() => setEditingClass(true)}>Chỉnh sửa thông tin</Button></div>}
              <SwimClassDetailSummary swimClass={swimClass} now={now} showRegistrationInfo showAvailability={false} />
            </div> },
          ]} />
        </> : <>
          <dl className="swim-class-customer-highlights" aria-label="Thông tin chính của lớp">
            <div><dt>Học phí</dt><dd>{Number(swimClass.fee).toLocaleString('vi-VN')} <small>đ</small></dd></div>
            <div><dt>Số buổi học</dt><dd>{sessionCount} <small>buổi</small></dd></div>
            <div><dt>Huấn luyện viên</dt><dd>{swimClass.coachName || 'Chưa cập nhật'}</dd></div>
          </dl>
          {swimClass.status === 'Inactive' && <Alert type="warning" showIcon title="Lớp đã ngừng hoạt động"
            description={swimClass.inactiveReason ? `Lý do: ${swimClass.inactiveReason}` : 'Bạn có thể xem lại lịch học và thông tin lớp.'} />}
          <div className="swim-class-customer-layout">
            <div className="swim-class-customer-content" ref={customerContentRef}>
              <Tabs className="swim-class-customer-tabs" activeKey={customerTab} onChange={changeDetailTab} items={[
                { key: 'schedule', label: 'Lịch học', icon: <CalendarOutlined aria-hidden="true" />, children:
                  <SwimClassSessionSchedule key={swimClass.id} sessions={swimClass.sessions || []} now={now} enableFilters /> },
                { key: 'information', label: 'Thông tin lớp', icon: <BookOutlined aria-hidden="true" />, children:
                  <SwimClassDetailSummary swimClass={swimClass} now={now} showRegistrationInfo={showRegistrationInfo} showAvailability={false} /> },
              ]} />
            </div>
            <aside className="swim-class-customer-sidebar" aria-label="Tham gia và theo dõi lớp học">
              <SwimClassRegistrationActions key={swimClass.id} swimClass={swimClass} userId={session?.id} now={now}
                accessMode={!session ? 'guest' : canOpenCoachView ? 'coach' : isCustomer ? 'customer' : 'restricted'}
                registrationQuery={registrationQuery} onRefresh={() => detail.refetch()} onViewSchedule={showCustomerSchedule} />
            </aside>
          </div>
        </>}
        {isOwner && editingClass && <SwimClassEditModal swimClass={swimClass} open
          onClose={() => setEditingClass(false)} onReload={() => detail.refetch()} />}
        {isOwner && editingSession && <SwimClassSessionEditModal classId={swimClass.id} session={editingSession}
          onClose={() => setEditingSession(null)} onReload={() => detail.refetch()} />}
        {isOwner && (deactivating || cancellingSession) && <SwimClassCancelModal
          swimClass={swimClass} session={cancellingSession}
          onClose={() => { setDeactivating(false); setCancellingSession(null) }}
          onReload={() => detail.refetch()} />}
      </>}
    </div>
  </ConfigProvider>
}
