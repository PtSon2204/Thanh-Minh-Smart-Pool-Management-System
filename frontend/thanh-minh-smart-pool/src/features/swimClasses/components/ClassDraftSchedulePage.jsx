import { useEffect, useRef, useState } from 'react'
import { ArrowLeftOutlined, BookOutlined, CalendarOutlined, CheckCircleOutlined, EditOutlined, EyeOutlined, FormOutlined, PlusOutlined } from '@ant-design/icons'
import { Alert, Button, ConfigProvider, Form, Popconfirm, Steps, Tag, Typography, message } from 'antd'
import { useActivateSwimClass, useCreateClassSessions, useSwimClassCoaches } from '../hooks/useSwimClassManagement'
import { applyClassServerErrors, classServerMessage } from '../utils/classDisplay'
import { findRequestedOverlap, utcTimeToVietnamPicker, vietnamPickerTimeToUtc } from '../utils/classSchedule'
import ClassDraftSummary from './ClassDraftSummary'
import ClassScheduleReview from './ClassScheduleReview'
import ClassSessionsEditor from './ClassSessionsEditor'
import SwimClassCancelModal from './SwimClassCancelModal'
import SwimClassSessionEditModal from './SwimClassSessionEditModal'

const { Text, Title } = Typography

export default function ClassDraftSchedulePage({ draft, onClassChange, onReload, onStartNew, onEditClass, viewHref, viewLabel, pendingSessions = [] }) {
  const [form] = Form.useForm()
  const enteredSessions = Form.useWatch('sessions', form)
  const hasUnsavedSessions = enteredSessions?.some(item => item?.startsAt || item?.endsAt) || false
  const restoredPending = useRef(false)
  const [sessionsError, setSessionsError] = useState(null)
  const [activationError, setActivationError] = useState(null)
  const [conflicts, setConflicts] = useState([])
  const [cancellingSession, setCancellingSession] = useState(null)
  const [editingSession, setEditingSession] = useState(null)
  const [now, setNow] = useState(() => Date.now())
  const coachesQuery = useSwimClassCoaches(true)
  const coaches = coachesQuery.data || []
  const createSessions = useCreateClassSessions()
  const activate = useActivateSwimClass()

  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 60_000)
    return () => clearInterval(timer)
  }, [])

  useEffect(() => {
    if (restoredPending.current || pendingSessions.length === 0) return
    restoredPending.current = true
    form.setFieldsValue({ sessions: pendingSessions.map(item => ({
      startsAt: utcTimeToVietnamPicker(item.startsAt),
      endsAt: utcTimeToVietnamPicker(item.endsAt),
    })) })
  }, [form, pendingSessions])

  async function submitSessions(values) {
    if (createSessions.isPending || activate.isPending) return
    setSessionsError(null)
    setConflicts([])
    const scheduled = draft.sessions.filter(item => item.status === 'Scheduled')
    const overlap = findRequestedOverlap([
      ...scheduled.map(item => ({
        startsAt: utcTimeToVietnamPicker(item.startsAt),
        endsAt: utcTimeToVietnamPicker(item.endsAt),
      })),
      ...values.sessions,
    ])
    if (overlap) {
      const formIndex = overlap.index - scheduled.length
      if (formIndex >= 0) form.setFields([{ name: ['sessions', formIndex, 'startsAt'], errors: ['Trùng với buổi đã lưu.'] }])
      setSessionsError('Buổi học bị trùng với lịch đã lưu hoặc buổi khác đang nhập.')
      return
    }
    try {
      const saved = await createSessions.mutateAsync({
        classId: draft.id,
        sessions: values.sessions.map(item => ({
          startsAt: vietnamPickerTimeToUtc(item.startsAt),
          endsAt: vietnamPickerTimeToUtc(item.endsAt),
        })),
      })
      onClassChange?.({ ...draft, sessions: [...draft.sessions, ...(saved.sessions || [])] })
      form.resetFields()
      form.setFieldsValue({ sessions: [{}] })
      message.success('Đã lưu buổi học.')
      await onReload?.()
    } catch (error) {
      applyClassServerErrors(form, error)
      setConflicts(error?.response?.data?.conflicts || [])
      setSessionsError(classServerMessage(error, 'Không thể lưu lịch học. Vui lòng thử lại.'))
    }
  }

  async function activateClass() {
    if (activate.isPending || createSessions.isPending || hasUnsavedSessions || pendingSessions.length > 0) return
    setActivationError(null)
    try {
      const activated = await activate.mutateAsync(draft.id)
      onClassChange?.({ ...draft, ...activated })
      message.success('Đã mở tuyển sinh. Lớp nhận yêu cầu trong thời gian đăng ký đã thiết lập.')
      await onReload?.()
    } catch (error) {
      setActivationError(classServerMessage(error, 'Không thể mở tuyển sinh. Vui lòng thử lại.'))
    }
  }

  return <ConfigProvider theme={{ token: { colorPrimary: '#0077b6', colorInfo: '#0077b6', borderRadius: 8 } }}>
    <div className="swim-class-create-page swim-class-create-page--coach">
      <Button className="swim-class-create-back" type="text" icon={<ArrowLeftOutlined />} href="/coach/classes">Về lớp dạy của tôi</Button>
      <header className="swim-class-page-header">
        <div className="swim-class-page-title">
          <span className="swim-class-page-icon"><BookOutlined /></span>
          <div><span className="swim-class-eyebrow">GÓC HUẤN LUYỆN VIÊN</span><Title level={2}>Tạo lớp và lịch học</Title>
            <Text type="secondary">Thiết lập lớp của bạn và sắp xếp các buổi học.</Text></div>
        </div>
        <div className="swim-class-page-header-actions">
          {onStartNew && <Popconfirm title="Tạo lớp mới?" description="Lớp hiện tại vẫn được lưu và có thể mở lại từ danh sách lớp."
            okText="Tạo lớp mới" cancelText="Ở lại" onConfirm={onStartNew}>
            <Button icon={<PlusOutlined />}>Tạo lớp khác</Button>
          </Popconfirm>}
          {onEditClass && <Button icon={<EditOutlined />} onClick={onEditClass}>Sửa thông tin lớp</Button>}
          <Tag color="processing">Bản nháp đã lưu</Tag>
        </div>
      </header>

      <section className="swim-class-step-panel" aria-label="Tiến độ tạo lớp">
        <Steps current={1} responsive items={[
          { title: 'Thông tin lớp', icon: <FormOutlined /> },
          { title: 'Lịch học', icon: <CalendarOutlined /> },
          { title: 'Mở tuyển sinh', icon: <CheckCircleOutlined /> },
        ]} />
      </section>

      <div className="swim-class-flow-next" role="status">
        <div><strong>2. Sắp lịch và mở đăng ký</strong>
          <span>Nhập buổi học, bấm “Lưu buổi học”, rồi kiểm tra lịch đã lưu để mở tuyển sinh. Lớp nháp chưa hiển thị cho học viên.</span></div>
        <Button icon={<EyeOutlined />} href={viewHref || `/coach/classes/${draft.id}`}>{viewLabel || 'Xem lớp nháp'}</Button>
      </div>

      <div className="swim-class-schedule-layout">
        <ClassDraftSummary draft={draft} coaches={coaches} />
        <div className="swim-class-schedule-main">
          {pendingSessions.length > 0 && <Alert type="info" showIcon
            title={`${pendingSessions.length} buổi từ bản nháp cũ chưa được lưu`}
            description="Các buổi này đã được điền vào biểu mẫu. Hãy kiểm tra và bấm Lưu buổi học trước khi mở tuyển sinh." />}
          <ClassSessionsEditor form={form} onFinish={submitSessions} pending={createSessions.isPending || activate.isPending}
            coaches={coaches} error={sessionsError} conflicts={conflicts}
            onValuesChange={() => { setConflicts([]); setSessionsError(null) }} />
          <ClassScheduleReview draft={draft} coaches={coaches} now={now} activationError={activationError}
            activating={activate.isPending} savingSessions={createSessions.isPending || pendingSessions.length > 0}
            hasUnsavedSessions={hasUnsavedSessions}
            onActivate={activateClass} onEditSession={setEditingSession} onCancelSession={setCancellingSession} />
        </div>
      </div>
      {cancellingSession && <SwimClassCancelModal swimClass={draft} session={cancellingSession}
        onClose={() => setCancellingSession(null)} onReload={onReload} />}
      {editingSession && <SwimClassSessionEditModal classId={draft.id} session={editingSession}
        onClose={() => setEditingSession(null)} onReload={onReload} />}
    </div>
  </ConfigProvider>
}
