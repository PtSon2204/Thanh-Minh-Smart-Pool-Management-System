import { useEffect, useState } from 'react'
import { Alert, Button, ConfigProvider, Modal, Spin, message } from 'antd'
import { ArrowLeftOutlined, BookOutlined, EditOutlined, ReloadOutlined, SettingOutlined, StopOutlined, TeamOutlined } from '@ant-design/icons'
import { useLocation, useNavigate, useParams } from 'react-router-dom'
import { useQueryClient } from '@tanstack/react-query'
import { useAuthStore } from '../../auth/store/authStore'
import { hasSessionRole } from '../../auth/utils/sessionRoles'
import { useSwimClassDetail } from '../hooks/useSwimClasses'
import { useMyClassRegistration } from '../hooks/useClassRegistration'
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
import '../styles/swimClassManagement.css'
import '../styles/swimClassDetail.css'

export default function SwimClassDetailView() {
  const { classId } = useParams()
  const navigate = useNavigate()
  const location = useLocation()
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
          <div className="swim-class-detail-heading"><span className="swim-class-detail-icon"><BookOutlined /></span><div><small>CHI TIẾT LỚP DẠY BƠI</small><h1>{swimClass.name}</h1><SwimClassStatusTag status={swimClass.status} /></div></div>
          <div className="swim-class-detail-header-actions">
            {canOpenCoachView && <Button icon={<SettingOutlined />} onClick={() => navigate(`/coach/classes/${swimClass.id}`)}>Quản lý lớp</Button>}
            {isOwner && <Button type="primary" icon={<TeamOutlined />} onClick={() => navigate(`/coach/classes/${swimClass.id}/students`)}>Xem danh sách học viên</Button>}
            {isOwner && swimClass.canComplete &&
              <Button onClick={() => Modal.confirm({ title: 'Kết thúc lớp học?',
                content: 'Sau khi kết thúc, Coach không thể sửa điểm danh hoặc thông tin lớp. Coach vẫn có thể sửa nhận xét học viên.',
                onOk: async () => { try { await swimClassService.completeClass(swimClass.id); message.success('Đã kết thúc lớp.'); await invalidateClassQueries(queryClient) }
                  catch (error) { message.error(error?.response?.data?.message || 'Không thể kết thúc lớp.') } }
              })}>Kết thúc lớp</Button>}
            {isOwner && ['Draft', 'Registering', 'Active'].includes(swimClass.status) && <>
              <Button icon={<EditOutlined />} onClick={() => setEditingClass(true)}>Sửa thông tin lớp</Button>
              {hasRemainingSession && <Button danger icon={<StopOutlined />} onClick={() => setDeactivating(true)}>Ngừng lớp</Button>}
            </>}
          </div>
        </header>
        {role === 'CUSTOMER' && !session && <Alert type="info" showIcon title="Đăng nhập để đăng ký lớp học bơi"
          action={<Button type="primary" onClick={() => navigate('/dang-nhap', { state: { returnTo: `/lop-hoc/${classId}` } })}>Đăng nhập để đăng ký</Button>} />}
        {role === 'CUSTOMER' && isCustomer && !canOpenCoachView && <SwimClassRegistrationActions key={swimClass.id} swimClass={swimClass}
          userId={session.id} now={now} registrationQuery={registrationQuery} onRefresh={() => detail.refetch()} />}
        <SwimClassDetailSummary swimClass={swimClass} now={now} showRegistrationInfo={showRegistrationInfo} />
        {swimClass.status === 'Inactive' && swimClass.inactiveReason &&
          <Alert type="warning" showIcon title="Lớp đã ngừng hoạt động" description={`Lý do: ${swimClass.inactiveReason}`} />}
        {isOwner && ['Draft', 'Registering', 'Active'].includes(swimClass.status) && <SwimClassDraftActions swimClass={swimClass} now={now} />}
        <SwimClassSessionSchedule sessions={swimClass.sessions || []} now={now}
          attendanceCoachUserId={session?.id}
          onViewAttendance={role === 'COACH' ? item => navigate(
            `/coach/classes/${swimClass.id}/sessions/${item.id}/attendances`,
            { state: { startsAt: item.startsAt, endsAt: item.endsAt, classStatus: swimClass.status } }) : undefined}
          onEditSession={isOwner && ['Draft', 'Registering', 'Active'].includes(swimClass.status) ? setEditingSession : undefined}
          onCancelSession={isOwner && ['Draft', 'Registering', 'Active'].includes(swimClass.status) ? setCancellingSession : undefined} />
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
