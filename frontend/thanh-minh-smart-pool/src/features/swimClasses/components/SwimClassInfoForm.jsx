import { ClockCircleOutlined, FormOutlined, SaveOutlined } from '@ant-design/icons'
import { Alert, Button, Card, DatePicker, Form, Input, InputNumber } from 'antd'
import { vietnamPickerTimeToUtc } from '../utils/classSchedule'

const DATE_FORMAT = 'DD/MM/YYYY HH:mm'
const TIME_PICKER = { format: 'HH:mm', minuteStep: 15 }

export default function SwimClassInfoForm({ form, onFinish, pending, error }) {
  return <Card className="swim-class-form-card" title={<><FormOutlined /> Thông tin lớp học</>}>
    <p className="swim-class-card-intro">Bạn sẽ phụ trách lớp này. Bước này chỉ lưu bản nháp; bạn sẽ thêm lịch học và mở tuyển sinh ở bước tiếp theo.</p>
    {error && <Alert className="swim-class-form-alert" type="error" showIcon title="Chưa tạo được lớp" description={error} />}
    <Form form={form} layout="vertical" initialValues={{ capacity: 5, fee: 0 }} onFinish={onFinish} disabled={pending} scrollToFirstError={{ focus: true }}>
      <div className="swim-class-form-section">
        <h3>Thông tin cơ bản</h3>
        <div className="swim-class-form-grid">
          <Form.Item className="swim-class-span-full" label="Tên lớp" name="name" rules={[
            { required: true, whitespace: true, message: 'Nhập tên lớp.' },
            { transform: (value) => value?.trim(), max: 150, message: 'Tên lớp tối đa 150 ký tự.' },
          ]}><Input maxLength={150} showCount placeholder="Ví dụ: Lớp bơi căn bản buổi sáng" /></Form.Item>
          <Form.Item className="swim-class-span-full" label="Mô tả" name="description"><Input.TextArea rows={3} placeholder="Thông tin dành cho học viên và phụ huynh" /></Form.Item>
          <Form.Item label="Sức chứa" name="capacity" rules={[{ required: true, message: 'Nhập sức chứa.' }, { type: 'number', min: 1, max: 5, message: 'Sức chứa phải từ 1 đến 5 học viên.' }]}><InputNumber min={1} max={5} precision={0} className="swim-class-full-width" addonAfter="học viên" /></Form.Item>
          <Form.Item label="Học phí" name="fee" rules={[{ required: true, message: 'Nhập học phí.' }, { type: 'number', min: 0, message: 'Học phí không được âm.' }]}><InputNumber min={0} precision={2} className="swim-class-full-width" addonAfter="VNĐ" /></Form.Item>
        </div>
      </div>
      <div className="swim-class-form-section">
        <h3>Thời gian đăng ký</h3>
        <p className="swim-class-card-intro">Đây là thời gian nhận yêu cầu tham gia, không phải lịch học. Hạn đăng ký phải kết thúc trước hoặc đúng giờ bắt đầu buổi học đầu tiên.</p>
        <div className="swim-class-form-grid">
          <Form.Item label="Bắt đầu nhận đăng ký" name="registrationStartAt" rules={[
            { required: true, message: 'Chọn thời gian bắt đầu.' },
            { validator: (_, value) => !value || Date.parse(vietnamPickerTimeToUtc(value)) > Date.now()
              ? Promise.resolve() : Promise.reject(new Error('Thời gian bắt đầu đăng ký phải trong tương lai.')) },
          ]}><DatePicker className="swim-class-full-width" showTime={TIME_PICKER} format={DATE_FORMAT} placeholder="Ngày và giờ" /></Form.Item>
          <Form.Item label="Kết thúc nhận đăng ký" name="registrationEndAt" dependencies={['registrationStartAt']} rules={[
            { required: true, message: 'Chọn thời gian kết thúc.' },
            ({ getFieldValue }) => ({ validator(_, value) {
              const start = getFieldValue('registrationStartAt')
              return !value || !start || vietnamPickerTimeToUtc(value) > vietnamPickerTimeToUtc(start)
                ? Promise.resolve() : Promise.reject(new Error('Thời gian kết thúc phải sau thời gian bắt đầu.'))
            } }),
          ]}><DatePicker className="swim-class-full-width" showTime={TIME_PICKER} format={DATE_FORMAT} placeholder="Ngày và giờ" /></Form.Item>
        </div>
      </div>
      <div className="swim-class-time-note"><ClockCircleOutlined /> Thời gian hiển thị theo giờ Việt Nam (UTC+7).</div>
      <div className="swim-class-actions"><Button type="primary" htmlType="submit" size="large" icon={<SaveOutlined />} loading={pending}>Lưu bản nháp & thêm lịch học</Button></div>
    </Form>
  </Card>
}
