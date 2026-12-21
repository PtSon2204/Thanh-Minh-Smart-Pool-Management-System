import SafetySnapshotImage from './SafetySnapshotImage'
import { useState } from 'react'
import { Alert, Button, Space, Tag } from 'antd'
import { useAuthStore } from '../../auth/store/authStore'
import AlertActionButtons from './AlertActionButtons'

// Popup cảnh báo toàn cục: hiển thị trên mọi trang khi người dùng có quyền nhận
// cảnh báo an toàn. Chi tiết LIVE mở camera trong dialog, không đổi trang.
export default function GlobalAlertPopup({ alert, isCritical, onDismiss, onViewLive }) {
  const [readyImage, setReadyImage] = useState(null)
  // Escalation may reuse the URL. Remount the image for each revision so a
  // cached image fires onLoad again and releases the popup's image-ready gate.
  const imageVersion = `${alert.id}:${alert.severity}:${alert.observedAt || alert.createdAt}`
  // Archiving the same snapshot must not make an already visible popup blink.
  const imageSrc = readyImage?.version === imageVersion ? readyImage.src : alert.imageUrl
  // Chỉ operator an toàn (ADMIN / LIFEGUARD) được mở chi tiết LIVE — khớp host GlobalSafetyAlertsHost.
  const canViewDetail = useAuthStore(state => {
    const role = state.session?.role?.toUpperCase()
    return role === 'ADMIN' || role === 'LIFEGUARD'
  })

  const detail = () => {
    onViewLive?.(alert)
    onDismiss(alert.id)
  }

  const color = isCritical(alert) ? '#EF4444' : '#F97316'
  const sourceName = alert.cameraName || 'Camera'

  return (
    <Alert
      className="safety-global-alert"
      type={isCritical(alert) ? 'error' : 'warning'}
      showIcon
      style={{ borderLeft: `4px solid ${color}`, borderRadius: 10,
        display: readyImage?.version === imageVersion && imageSrc ? undefined : 'none' }}
      title={
        <div className="safety-global-alert-body">
          <Space wrap>
            <Tag color={color}>{isCritical(alert) ? 'Khẩn cấp' : 'Chú ý'}</Tag>
            <strong>{sourceName}</strong>
            {alert.location && <span>· {alert.location}</span>}
            {<span>· {new Date(alert.observedAt || alert.createdAt).toLocaleString('vi-VN')}</span>}
          </Space>
          {imageSrc
            ? <SafetySnapshotImage key={imageVersion} className="safety-global-alert-image" src={imageSrc} width="100%" alt="Ảnh sự cố" preview={false}
                onLoad={() => setReadyImage({ version: imageVersion, src: imageSrc })} />
            : <Tag>Ảnh sự cố đang được xử lý</Tag>}
          <Space wrap>
            {canViewDetail && <Button type="primary" size="small" onClick={detail}>Xem chi tiết</Button>}
            <AlertActionButtons alert={alert} onHandled={() => onDismiss(alert.id)} />
          </Space>
        </div>
      }
    />
  )
}
