import { useEffect, useState } from 'react'
import { Alert, Button, DatePicker, Form, Modal, TimePicker, message } from 'antd'
import { useUpdateClassSession } from '../hooks/useSwimClassManagement'
import { applyClassServerErrors, classServerMessage } from '../utils/classDisplay'
import { CLASS_HOURS_LABEL, formatVietnamTime, isClassHourStart, isWithinClassHours, utcTimeToVietnamPicker, vietnamPickerTimeToUtc } from '../utils/classSchedule'

const TIME_PICKER = { format: 'HH:mm', minuteStep: 15 }

export default function SwimClassSessionEditModal({ classId, session, onClose, onReload }) {
  const [form] = Form.useForm()
  const [error, setError] = useState(null)
  const [conflicts, setConflicts] = useState([])
  const update = useUpdateClassSession()

  useEffect(() => {
    if (!session) return
    form.setFieldsValue({
      startsAt: utcTimeToVietnamPicker(session.startsAt),
      endsAt: utcTimeToVietnamPicker(session.endsAt),
    })
  }, [session, form])

  async function submit(values) {
    setError(null)
    setConflicts([])
    try {
      await update.mutateAsync({
        classId,
        sessionId: session.id,
        payload: {
          startsAt: vietnamPickerTimeToUtc(values.startsAt),
          endsAt: vietnamPickerTimeToUtc(values.endsAt),
          expectedUpdatedAt: session.updatedAt,
        },
      })
      onClose()
      message.success('Đã cập nhật buổi học.')
      onReload?.()
    } catch (requestError) {
      applyClassServerErrors(form, requestError)
      setConflicts(requestError?.response?.data?.conflicts || [])
      setError(classServerMessage(requestError, 'Không thể cập nhật buổi học. Vui lòng thử lại.'))
    }
  }

  return <Modal rootClassName="swim-class-action-modal" title="Chỉnh sửa buổi học" open={Boolean(session)} onCancel={onClose} footer={null}
    width={560} destroyOnHidden maskClosable={!update.isPending} closable={!update.isPending}>
    <p className="swim-class-detail-description">Lịch hiện tại: <strong>{formatVietnamTime(session.startsAt)} – {formatVietnamTime(session.endsAt).slice(-5)}</strong>. Chọn ngày và giờ mới bên dưới.</p>
    {error && <Alert className="swim-class-form-alert" type="error" showIcon title={error}
      action={update.isError && update.error?.response?.status === 409 && conflicts.length === 0
        ? <Button size="small" onClick={() => { onClose(); onReload() }}>Tải lại dữ liệu</Button> : undefined} />}
    {conflicts.length > 0 && <Alert className="swim-class-form-alert" type="warning" showIcon title="Lịch bị trùng"
      description={<ul className="swim-class-conflict-list">{conflicts.map((item, index) =>
        <li key={`${item.conflictingSessionId || index}-${item.reason}`}>
          {item.reason === 'coach_overlap' ? 'Bạn đã có lớp khác trong khung giờ này' : 'Lớp đã có buổi học cùng giờ'}.
          {' '}Khung giờ yêu cầu: {formatVietnamTime(item.startsAt)}–{formatVietnamTime(item.endsAt)}
        </li>)}</ul>} />}
    <Form form={form} layout="vertical" onFinish={submit} disabled={update.isPending}
      onValuesChange={(changed, values) => {
        setError(null); setConflicts([])
        if (Object.hasOwn(changed, 'startsAt')) {
          const start = changed.startsAt
          const end = values.endsAt
          form.setFieldValue('endsAt', start
            ? (end ? start.hour(end.hour()).minute(end.minute()) : start.add(1, 'hour')) : null)
        }
      }}>
      <div className="swim-class-form-grid">
        <Form.Item label="Bắt đầu" name="startsAt" rules={[
          { required: true, message: 'Chọn giờ bắt đầu.' },
          { validator: (_, value) => !value || Date.parse(vietnamPickerTimeToUtc(value)) > Date.now()
            ? Promise.resolve() : Promise.reject(new Error('Buổi học phải bắt đầu trong tương lai.')) },
          { validator: (_, value) => isClassHourStart(value)
            ? Promise.resolve() : Promise.reject(new Error(`Giờ bắt đầu phải trong giờ mở cửa: ${CLASS_HOURS_LABEL}.`)) },
        ]}><DatePicker className="swim-class-full-width" showTime={TIME_PICKER} format="DD/MM/YYYY HH:mm" /></Form.Item>
        <Form.Item label="Kết thúc (cùng ngày)" name="endsAt" dependencies={['startsAt']}
          getValueFromEvent={time => {
            const start = form.getFieldValue('startsAt')
            return time && start ? start.hour(time.hour()).minute(time.minute()).second(0) : null
          }} rules={[
          { required: true, message: 'Chọn giờ kết thúc.' },
          ({ getFieldValue }) => ({ validator(_, value) {
            const start = getFieldValue('startsAt')
            if (!value || !start) return Promise.resolve()
            if (!value.isSame(start, 'day')) return Promise.reject(new Error('Giờ kết thúc phải cùng ngày với giờ bắt đầu.'))
            if (vietnamPickerTimeToUtc(value) <= vietnamPickerTimeToUtc(start))
              return Promise.reject(new Error('Giờ kết thúc phải sau giờ bắt đầu.'))
            return isWithinClassHours(start, value)
              ? Promise.resolve() : Promise.reject(new Error(`Buổi học phải nằm trọn trong một ca mở cửa: ${CLASS_HOURS_LABEL}.`))
          } }),
        ]}><TimePicker className="swim-class-full-width" format="HH:mm" minuteStep={15} placeholder="Giờ kết thúc" /></Form.Item>
      </div>
      <p className="swim-class-detail-timezone">Giờ Việt Nam (UTC+7). Mỗi buổi phải nằm trọn trong một ca mở cửa: {CLASS_HOURS_LABEL}.</p>
      <div className="swim-class-edit-actions"><Button onClick={onClose} disabled={update.isPending}>Hủy</Button>
        <Button type="primary" htmlType="submit" loading={update.isPending}>Lưu thay đổi</Button></div>
    </Form>
  </Modal>
}
