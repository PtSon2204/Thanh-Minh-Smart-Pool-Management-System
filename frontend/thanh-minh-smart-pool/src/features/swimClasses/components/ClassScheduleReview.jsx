import { CheckCircleOutlined, EditOutlined, StopOutlined } from '@ant-design/icons'
import { Alert, Button, Card, Empty, Tag } from 'antd'
import { coachName } from '../utils/classDisplay'
import { formatVietnamTime } from '../utils/classSchedule'
import { canActivateClass } from '../utils/classAvailability'

export default function ClassScheduleReview({ draft, coaches, now, activationError, activating, savingSessions, hasUnsavedSessions = false, onActivate, onEditSession, onCancelSession }) {
  const scheduledCount = draft.sessions.filter(item => item.status === 'Scheduled').length
  const futureStarts = draft.sessions.filter(item => item.status === 'Scheduled' && Date.parse(item.startsAt) > now).map(item => Date.parse(item.startsAt))
  const validDeadline = futureStarts.length > 0 && Date.parse(draft.registrationEndAt) <= Math.min(...futureStarts)
  return <>
    <Card className="swim-class-saved-card" title={`Buổi đã lưu (${scheduledCount})`}>
      {draft.sessions.length === 0 ? <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="Chưa có buổi học. Hãy thêm buổi vào bản nháp trước khi mở tuyển sinh." /> : <div className="swim-class-saved-list">
        {draft.sessions.map((item, index) => <div className="swim-class-saved-row" key={item.id}>
          <span className="swim-class-saved-number">{String(index + 1).padStart(2, '0')}</span>
          <div><strong>{formatVietnamTime(item.startsAt)} – {formatVietnamTime(item.endsAt).slice(-5)}</strong><span>Huấn luyện viên: {coachName(coaches, item.coachUserId)}</span></div>
          <Tag color={item.status === 'Cancelled' ? 'default' : 'blue'}>{item.status === 'Cancelled' ? 'Đã hủy' : 'Đã xếp lịch'}</Tag>
          {item.status === 'Scheduled' && Date.parse(item.startsAt) > now &&
            <Button type="text" icon={<EditOutlined />} disabled={activating || savingSessions}
              onClick={() => onEditSession(item)} aria-label={`Sửa buổi học ${index + 1}`}>Sửa buổi</Button>}
          {item.status === 'Scheduled' && Date.parse(item.startsAt) > now &&
            <Button danger type="text" icon={<StopOutlined />} disabled={activating || savingSessions}
              onClick={() => onCancelSession(item)} aria-label={`Hủy buổi học ${index + 1}`}>Hủy buổi</Button>}
        </div>)}
      </div>}
    </Card>
    <Card className="swim-class-activate-card">
      <div><strong>Kiểm tra trước khi mở tuyển sinh</strong><p>Sau khi mở, học viên có thể gửi yêu cầu trong khoảng thời gian nhận đăng ký của lớp.</p></div>
      <ul className="swim-class-activation-checklist">
        <li><Tag color={futureStarts.length ? 'success' : 'default'}>{futureStarts.length ? 'Đã đủ' : 'Cần bổ sung'}</Tag> Có ít nhất một buổi học tương lai đã lưu.</li>
        <li><Tag color={validDeadline ? 'success' : 'default'}>{validDeadline ? 'Hợp lệ' : 'Cần kiểm tra'}</Tag> Hạn đăng ký kết thúc không muộn hơn buổi đầu tiên.</li>
        <li><Tag color={!hasUnsavedSessions && !savingSessions ? 'success' : 'warning'}>{!hasUnsavedSessions && !savingSessions ? 'Đã lưu' : 'Chưa xong'}</Tag> Lưu các buổi đang nhập trước khi mở lớp.</li>
      </ul>
      {hasUnsavedSessions && <Alert type="warning" showIcon title="Bạn còn buổi học chưa lưu"
        description="Bấm “Lưu buổi học” ở biểu mẫu phía trên, hoặc xóa ngày giờ đang nhập nếu không muốn thêm buổi đó." />}
      {activationError && <Alert type="error" showIcon title={activationError} className="swim-class-form-alert" />}
      <Button type="primary" icon={<CheckCircleOutlined />} size="large" disabled={!canActivateClass(draft, now) || savingSessions || hasUnsavedSessions} loading={activating} onClick={onActivate}>Mở tuyển sinh</Button>
    </Card>
  </>
}
