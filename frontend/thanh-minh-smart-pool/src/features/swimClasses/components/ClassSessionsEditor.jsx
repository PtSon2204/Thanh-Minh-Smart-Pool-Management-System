import { CalendarOutlined, ClockCircleOutlined, DeleteOutlined, PlusOutlined, SaveOutlined } from '@ant-design/icons'
import { Alert, Button, Card, DatePicker, Form, TimePicker } from 'antd'
import { conflictDescription } from '../utils/classDisplay'
import { CLASS_HOURS_LABEL, isClassHourStart, isWithinClassHours, vietnamPickerTimeToUtc } from '../utils/classSchedule'

const DATE_FORMAT = 'DD/MM/YYYY HH:mm'
const TIME_PICKER = { format: 'HH:mm', minuteStep: 15 }

export default function ClassSessionsEditor({ form, onFinish, pending, coaches, error, conflicts, onValuesChange }) {
  function handleValuesChange(changedValues, values) {
    changedValues.sessions?.forEach((session, index) => {
      if (!session || !Object.hasOwn(session, 'startsAt')) return
      const start = session.startsAt
      const end = values.sessions?.[index]?.endsAt
      form.setFieldValue(['sessions', index, 'endsAt'], start
        ? (end ? start.hour(end.hour()).minute(end.minute()) : start.add(1, 'hour')) : null)
    })
    onValuesChange?.(changedValues, values)
  }

  return <Card className="swim-class-form-card" title={<><CalendarOutlined /> Thêm buổi học</>}>
    <p className="swim-class-card-intro">Chọn ngày giờ bắt đầu và giờ kết thúc cho từng buổi. Có thể thêm nhiều buổi rồi bấm “Lưu buổi học” một lần. Bạn trực tiếp phụ trách các buổi mới.</p>
    {error && <Alert className="swim-class-form-alert" type="error" showIcon title="Chưa lưu được lịch học" description={error} />}
    {conflicts.length > 0 && <Alert className="swim-class-form-alert" type="warning" showIcon title="Các buổi bị trùng lịch" description={<ul className="swim-class-conflict-list">{conflicts.map((conflict, index) => <li key={`${conflict.sessionIndex}-${index}`}>{conflictDescription(conflict, coaches)}</li>)}</ul>} />}
    <Form form={form} layout="vertical" initialValues={{ sessions: [{}] }} onFinish={onFinish} disabled={pending} onValuesChange={handleValuesChange} scrollToFirstError={{ focus: true }}>
      <Form.List name="sessions" rules={[{ validator: (_, value) => value?.length ? Promise.resolve() : Promise.reject(new Error('Cần ít nhất một buổi học.')) }]}>
        {(fields, { add, remove }, { errors }) => <>
          {fields.map((field, index) => <div className="swim-class-session-card" key={field.key}>
            <div className="swim-class-session-heading"><span>Buổi {index + 1}</span><Button type="text" danger icon={<DeleteOutlined />} disabled={fields.length === 1} onClick={() => remove(field.name)} aria-label={`Xóa buổi ${index + 1}`}>Xóa</Button></div>
            <div className="swim-class-form-grid">
              <Form.Item label="Bắt đầu" name={[field.name, 'startsAt']} rules={[
                { required: true, message: 'Chọn giờ bắt đầu.' },
                { validator: (_, value) => !value || Date.parse(vietnamPickerTimeToUtc(value)) > Date.now() ? Promise.resolve() : Promise.reject(new Error('Buổi học phải bắt đầu trong tương lai.')) },
                { validator: (_, value) => isClassHourStart(value) ? Promise.resolve() : Promise.reject(new Error(`Giờ bắt đầu phải trong giờ mở cửa: ${CLASS_HOURS_LABEL}.`)) },
              ]}><DatePicker className="swim-class-full-width" showTime={TIME_PICKER} format={DATE_FORMAT} placeholder="Ngày và giờ" /></Form.Item>
              <Form.Item label="Kết thúc (cùng ngày)" name={[field.name, 'endsAt']} dependencies={[['sessions', field.name, 'startsAt']]}
                getValueFromEvent={time => {
                  const start = form.getFieldValue(['sessions', field.name, 'startsAt'])
                  return time && start ? start.hour(time.hour()).minute(time.minute()).second(0) : null
                }} rules={[
                { required: true, message: 'Chọn giờ kết thúc.' },
                { validator: (_, value) => {
                  const start = form.getFieldValue(['sessions', field.name, 'startsAt'])
                  if (!value || !start) return Promise.resolve()
                  if (!value.isSame(start, 'day')) return Promise.reject(new Error('Giờ kết thúc phải cùng ngày với giờ bắt đầu.'))
                  if (vietnamPickerTimeToUtc(value) <= vietnamPickerTimeToUtc(start))
                    return Promise.reject(new Error('Giờ kết thúc phải sau giờ bắt đầu.'))
                  return isWithinClassHours(start, value)
                    ? Promise.resolve() : Promise.reject(new Error(`Buổi học phải nằm trọn trong một ca mở cửa: ${CLASS_HOURS_LABEL}.`))
                } },
              ]}><TimePicker className="swim-class-full-width" format="HH:mm" minuteStep={15} placeholder="Giờ kết thúc" /></Form.Item>
            </div>
          </div>)}
          <Form.ErrorList errors={errors} />
          <Button className="swim-class-add-session" type="dashed" icon={<PlusOutlined />} onClick={() => add({})}>Thêm buổi học</Button>
        </>}
      </Form.List>
      <div className="swim-class-time-note"><ClockCircleOutlined /> Giờ Việt Nam (UTC+7). Mỗi buổi phải nằm trọn trong một ca mở cửa: {CLASS_HOURS_LABEL}. Các buổi trùng nhau không thể lưu.</div>
      <div className="swim-class-actions"><Button type="primary" htmlType="submit" size="large" icon={<SaveOutlined />} loading={pending}>Lưu buổi học</Button></div>
    </Form>
  </Card>
}
