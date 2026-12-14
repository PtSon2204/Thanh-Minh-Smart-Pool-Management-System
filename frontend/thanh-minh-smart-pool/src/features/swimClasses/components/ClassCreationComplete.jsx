import { ArrowLeftOutlined, EyeOutlined, PlusOutlined } from '@ant-design/icons'
import { Button, Card, Result, Space } from 'antd'
import SwimClassStatusTag from './SwimClassStatusTag'

export default function ClassCreationComplete({ draft, onStartNew }) {
  return <Card className="swim-class-complete-card"><Result status="success" title="Đã mở tuyển sinh" subTitle={`${draft.name} đã có ${draft.sessions.filter(item => item.status === 'Scheduled').length} buổi học được lưu. Lớp nhận yêu cầu trong khoảng thời gian đã thiết lập. Vào danh sách học viên để duyệt yêu cầu tham gia.`} extra={<Space wrap><Button type="primary" icon={<EyeOutlined />} href={`/coach/classes/${draft.id}`}>Xem lớp và lịch học</Button><Button icon={<PlusOutlined />} onClick={onStartNew}>Tạo lớp khác</Button><Button icon={<ArrowLeftOutlined />} href="/coach/classes">Danh sách lớp</Button></Space>} />
    <div className="swim-class-complete-meta"><SwimClassStatusTag status={draft.status} /><span>Mã lớp: {draft.id}</span></div>
  </Card>
}
