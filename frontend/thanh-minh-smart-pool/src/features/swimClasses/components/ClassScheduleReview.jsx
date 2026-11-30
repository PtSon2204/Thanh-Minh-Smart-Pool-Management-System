import { CheckCircleOutlined, EditOutlined, StopOutlined } from '@ant-design/icons'
import { Alert, Button, Card, Empty, Tag } from 'antd'
import { coachName } from '../utils/classDisplay'
import { formatVietnamTime } from '../utils/classSchedule'
import { canActivateClass } from '../utils/classAvailability'

export default function ClassScheduleReview({ draft, coaches, now, activationError, activating, savingSessions, onActivate, onEditSession, onCancelSession }) {
  const scheduledCount = draft.sessions.filter(item => item.status === 'Scheduled').length
  return <>
    <Card className="swim-class-saved-card" title={`Buổi đã lưu (${scheduledCount})`}>
      {draft.sessions.length === 0 ? <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="Chưa có buổi học. Hãy thêm buổi vào bản nháp trước khi kích hoạt lớp." /> : <div className="swim-class-saved-list">
        {draft.sessions.map((item, index) => <div className="swim-class-saved-row" key={item.id}>
          <span className="swim-class-saved-number">{String(index + 1).padStart(2, '0')}</span>
          <div><strong>{formatVietnamTime(item.startsAt)} – {formatVietnamTime(item.endsAt).slice(-5)}</strong><span>Coach: {coachName(coaches, item.coachUserId)}</span></div>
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
      <div><strong>Sẵn sàng mở đăng ký?</strong><p>Lịch học đã được lưu. Cần ít nhất một buổi sắp tới và hạn đăng ký kết thúc không muộn hơn buổi đầu tiên.</p></div>
      {activationError && <Alert type="error" showIcon title={activationError} className="swim-class-form-alert" />}
      <Button type="primary" icon={<CheckCircleOutlined />} size="large" disabled={!canActivateClass(draft, now) || savingSessions} loading={activating} onClick={onActivate}>Kích hoạt lớp</Button>
    </Card>
  </>
}
