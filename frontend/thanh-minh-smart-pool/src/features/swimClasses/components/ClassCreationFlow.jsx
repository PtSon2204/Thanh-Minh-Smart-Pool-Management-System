import { useState } from 'react'
import { ArrowLeftOutlined, BookOutlined, CalendarOutlined, CheckCircleOutlined, EyeOutlined, FormOutlined } from '@ant-design/icons'
import { Button, ConfigProvider, Form, Steps, Tag, Typography } from 'antd'
import { useAuthStore } from '../../auth/store/authStore'
import { useCreateSwimClass } from '../hooks/useSwimClassManagement'
import { useSwimClassDetail } from '../hooks/useSwimClasses'
import { applyClassServerErrors, classServerMessage } from '../utils/classDisplay'
import { clearClassDraft, readClassDraft, saveClassDraft } from '../utils/classDraftStorage'
import { vietnamPickerTimeToUtc } from '../utils/classSchedule'
import ClassCreationComplete from './ClassCreationComplete'
import ClassDraftSchedulePage from './ClassDraftSchedulePage'
import SwimClassInfoForm from './SwimClassInfoForm'
import '../styles/swimClassManagement.css'

const { Text, Title } = Typography

export default function ClassCreationFlow() {
  const session = useAuthStore((state) => state.session)
  const userId = session?.id
  const [classForm] = Form.useForm()
  const [storedDraft, setStoredDraft] = useState(() => readClassDraft(userId))
  const [classError, setClassError] = useState(null)
  const detail = useSwimClassDetail(storedDraft?.id, userId, 'coach')
  const draft = detail.data || (storedDraft && {
    ...storedDraft, sessions: storedDraft.sessions.filter(item => !item.isLocal),
  })
  const stage = draft && draft.status !== 'Draft' ? 2 : draft ? 1 : 0
  const createClass = useCreateSwimClass()

  function updateDraft(next) {
    saveClassDraft(userId, next)
    setStoredDraft(next)
  }

  async function reloadDraft() {
    const result = await detail.refetch()
    if (result.data) {
      const pending = readClassDraft(userId)?.sessions.filter(item => item.isLocal) || []
      updateDraft({ ...result.data, sessions: [...result.data.sessions, ...pending] })
    }
  }

  async function submitClass(values) {
    if (createClass.isPending) return
    setClassError(null)
    try {
      const created = await createClass.mutateAsync({
        name: values.name.trim(),
        description: values.description?.trim() || null,
        capacity: values.capacity,
        fee: values.fee,
        registrationStartAt: vietnamPickerTimeToUtc(values.registrationStartAt),
        registrationEndAt: vietnamPickerTimeToUtc(values.registrationEndAt),
      })
      const next = { ...created, sessions: [] }
      updateDraft(next)
    } catch (error) {
      applyClassServerErrors(classForm, error)
      setClassError(classServerMessage(error, 'Không thể tạo lớp. Vui lòng thử lại.'))
    }
  }

  function startNewClass() {
    clearClassDraft(userId)
    classForm.resetFields()
    setStoredDraft(null)
    setClassError(null)
  }

  if (stage === 1) return <ClassDraftSchedulePage draft={draft} onClassChange={updateDraft}
    onReload={reloadDraft} onStartNew={startNewClass}
    pendingSessions={storedDraft?.sessions.filter(item => item.isLocal) || []} />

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
          <Tag color={stage === 2 ? 'success' : 'processing'}>{stage === 2 ? 'Đã mở tuyển sinh' : 'Lớp mới'}</Tag>
        </div>
      </header>

      <section className="swim-class-step-panel" aria-label="Tiến độ tạo lớp">
        <Steps current={stage} responsive items={[
          { title: 'Thông tin lớp', icon: <FormOutlined /> },
          { title: 'Lịch học', icon: <CalendarOutlined /> },
          { title: 'Mở tuyển sinh', icon: <CheckCircleOutlined /> },
        ]} />
      </section>

      <div className="swim-class-flow-next" role="status">
        <div><strong>{stage === 0 ? '1. Nhập thông tin lớp' : '3. Xem và quản lý lớp'}</strong>
          <span>{stage === 0 ? 'Lưu thông tin lớp trước khi thêm các buổi học.' : 'Lớp đã sẵn sàng. Mở trang lớp để xem lịch và chỉnh sửa từng buổi.'}</span></div>
        {draft && <Button icon={<EyeOutlined />} href={`/coach/classes/${draft.id}`}>Xem lớp</Button>}
      </div>

      {stage === 0 && <SwimClassInfoForm form={classForm} onFinish={submitClass} pending={createClass.isPending}
        error={classError} />}

      {stage === 2 && <ClassCreationComplete draft={draft} onStartNew={startNewClass} />}
    </div>
  </ConfigProvider>
}
