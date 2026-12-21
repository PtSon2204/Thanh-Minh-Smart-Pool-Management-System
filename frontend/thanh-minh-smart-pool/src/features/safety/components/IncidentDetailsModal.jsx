import { Button, Descriptions, Divider, Modal, Space, Spin, Tag, Typography } from 'antd'
import { ClockCircleOutlined, EnvironmentOutlined, HistoryOutlined, UserOutlined, VideoCameraOutlined } from '@ant-design/icons'
import dayjs from 'dayjs'
import SafetySnapshotImage from './SafetySnapshotImage'

const { Text } = Typography

export default function IncidentDetailsModal({ incident, open, loading, onClose }) {
  return (
  <Modal
    className="safety-modal"
    title={
      <Space wrap>
        <HistoryOutlined style={{ color: '#0077b6' }} />
        <span>Chi tiết sự cố & Cảnh báo cứu hộ</span>
        {incident?.incidentCode && (
          <Tag color="blue">{incident.incidentCode}</Tag>
        )}
      </Space>
    }
    open={open}
    onCancel={onClose}
    footer={[
      <Button key="close" type="primary" onClick={onClose}>
        Đóng
      </Button>,
    ]}
    width={680}
    centered
  >
    {loading ? <Spin tip="Đang tải chi tiết sự cố..." /> : incident && (
      <div className="incident-detail-body">
        <Descriptions bordered column={{ xs: 1, sm: 2 }} size="small">
          <Descriptions.Item label="Mã sự cố" span={1}>
            <Text strong copyable>
              {incident.incidentCode || 'INC-N/A'}
            </Text>
          </Descriptions.Item>
          <Descriptions.Item label="Khu vực" span={1}>
            <Tag color="cyan" icon={<EnvironmentOutlined />}>
              {incident.zone || 'Chưa xác định'}
            </Tag>
          </Descriptions.Item>

          <Descriptions.Item label="Thời gian xảy ra" span={1}>
            {dayjs(incident.incidentTime).format('HH:mm:ss DD/MM/YYYY')}
          </Descriptions.Item>
          <Descriptions.Item label="Nguồn phát hiện" span={1}>
            {incident.sourceType === 'Camera AI giám sát' ? (
              <Tag color="purple" icon={<VideoCameraOutlined />}>
                Camera AI giám sát
              </Tag>
            ) : (
              <Tag color="blue" icon={<UserOutlined />}>
                Cứu hộ viên phát hiện thực tế
              </Tag>
            )}
          </Descriptions.Item>
          <Descriptions.Item label="Người / Thiết bị báo" span={1}>
            <Space size={4}>
              {incident.sourceType === 'Camera AI giám sát' ? (
                <VideoCameraOutlined style={{ color: '#7c3aed' }} />
              ) : (
                <UserOutlined style={{ color: '#0284c7' }} />
              )}
              <span>
                {incident.reportedByName ||
                  (incident.sourceType === 'Camera AI giám sát' ? 'Hệ thống AI Camera' : 'Cứu hộ viên')}
              </span>
            </Space>
          </Descriptions.Item>

        </Descriptions>

        <Divider style={{ margin: '16px 0' }} />

        <div>
          <Text strong style={{ display: 'block', marginBottom: 6 }}>
            Mô tả tình huống ban đầu:
          </Text>
          <div className="incident-detail-desc-box">
            {incident.description || 'Không có mô tả chi tiết kèm theo.'}
          </div>
        </div>

        <Divider style={{ margin: '16px 0' }} />

        {/* Khối hiển thị hình ảnh từ Camera AI hoặc thông báo nếu cứu hộ phát hiện */}
        {incident.imageIncidents ? (
          <div className="incident-image-section">
            <div className="incident-section-header">
              <Space>
                <VideoCameraOutlined style={{ color: '#7c3aed', fontSize: 16 }} />
                <Text strong style={{ color: '#1e293b' }}>
                  {incident.sourceType === 'Camera AI giám sát' ? 'Hình ảnh trích xuất từ Camera AI:' : 'Hình ảnh sự cố do nhân viên cung cấp:'}
                </Text>
              </Space>
              <Tag color="purple">Ảnh chụp snapshot</Tag>
            </div>
            <div className="incident-image-container">
              <SafetySnapshotImage
                src={incident.imageIncidents}
                alt="Ảnh chụp sự cố"
                className="incident-camera-img"
                style={{
                  maxHeight: 340,
                  width: '100%',
                  objectFit: 'cover',
                  borderRadius: 8,
                }}
                fallback="https://placehold.co/600x340/e2e8f0/475569?text=Kh%C3%B4ng+t%E1%BA%A3i+%C4%91%C6%B0%E1%BB%A3c+%E1%BA%A3nh"
              />
              <div className="incident-image-caption">
                <span>
                  <ClockCircleOutlined style={{ marginRight: 4 }} />
                  Thời điểm chụp: {dayjs(incident.incidentTime).format('HH:mm:ss DD/MM/YYYY')}
                </span>
                <span className="incident-image-zoom-hint">Nhấp vào ảnh để phóng to</span>
              </div>
            </div>
          </div>
        ) : (
          <div className="incident-manual-source-notice">
            <Space align="start" size={12}>
              <div className="manual-source-icon">
                <UserOutlined />
              </div>
              <div>
                <div className="manual-source-title">
                  {incident.sourceType === 'Camera AI giám sát' ? 'Sự cố do Camera AI phát hiện' : 'Sự cố do cứu hộ viên phát hiện thực tế tại bể'}
                </div>
                <div className="manual-source-desc">
                  {incident.sourceType === 'Camera AI giám sát' ? 'Ảnh cảnh báo chưa sẵn sàng.' : 'Cảnh báo được nhân viên cứu hộ trực tiếp phát hiện. Chưa có hình ảnh kèm theo.'}
                </div>
              </div>
            </Space>
          </div>
        )}
      </div>
    )}
  </Modal>
  )
}
