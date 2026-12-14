import { useState } from 'react'
import { Alert, Button, Form, Modal, message } from 'antd'
import { PlusOutlined } from '@ant-design/icons'
import { useCreateClassSessions, useSwimClassCoaches } from '../hooks/useSwimClassManagement'
import { applyClassServerErrors, classServerMessage } from '../utils/classDisplay'
import { findRequestedOverlap, vietnamPickerTimeToUtc } from '../utils/classSchedule'
import ClassSessionsEditor from './ClassSessionsEditor'

export default function SwimClassDraftActions({ swimClass }) {
  const [editorOpen, setEditorOpen] = useState(false)
  const [form] = Form.useForm()
  const [error, setError] = useState(null)
  const [conflicts, setConflicts] = useState([])
  const coachesQuery = useSwimClassCoaches(editorOpen)
  const coaches = coachesQuery.data || []
  const createSessions = useCreateClassSessions()

  async function submitSessions(values) {
    if (createSessions.isPending) return
    setError(null)
    setConflicts([])
    const overlap = findRequestedOverlap(values.sessions)
    if (overlap) {
      form.setFields([{ name: ['sessions', overlap.index, 'startsAt'], errors: [`Trùng với buổi ${overlap.earlier + 1}.`] }])
      setError(`Buổi ${overlap.index + 1} trùng với buổi ${overlap.earlier + 1}.`)
      return
    }
    try {
      await createSessions.mutateAsync({
        classId: swimClass.id,
        sessions: values.sessions.map(session => ({
          startsAt: vietnamPickerTimeToUtc(session.startsAt),
          endsAt: vietnamPickerTimeToUtc(session.endsAt),
        })),
      })
      form.resetFields()
      setEditorOpen(false)
      message.success('Đã lưu lịch học.')
    } catch (requestError) {
      applyClassServerErrors(form, requestError)
      setConflicts(requestError?.response?.data?.conflicts || [])
      setError(classServerMessage(requestError, 'Không thể lưu lịch học. Vui lòng thử lại.'))
    }
  }

  return <>
    <Button icon={<PlusOutlined aria-hidden="true" />} onClick={() => setEditorOpen(true)}>Thêm buổi học</Button>
    <Modal rootClassName="swim-class-action-modal swim-class-add-sessions-modal" title="Thêm buổi học" open={editorOpen}
      width={760} footer={null} closable={!createSessions.isPending} maskClosable={!createSessions.isPending}
      keyboard={!createSessions.isPending} onCancel={() => { if (!createSessions.isPending) setEditorOpen(false) }}>
      {coachesQuery.isError && <Alert type="warning" showIcon title="Không tải được danh sách huấn luyện viên" action={<Button onClick={() => coachesQuery.refetch()}>Thử lại</Button>} />}
      <div className="swim-class-create-page swim-class-detail-session-editor">
      <ClassSessionsEditor form={form} onFinish={submitSessions} pending={createSessions.isPending}
        coaches={coaches}
        error={error} conflicts={conflicts} onValuesChange={() => { setError(null); setConflicts([]) }} />
      </div>
    </Modal>
  </>
}
