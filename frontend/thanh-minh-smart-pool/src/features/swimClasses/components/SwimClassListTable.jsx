import { Button, Empty, Spin, Table } from 'antd'
import { EyeOutlined } from '@ant-design/icons'
import { formatVietnamTime } from '../utils/classSchedule'
import SwimClassStatusTag from './SwimClassStatusTag'

const currency = new Intl.NumberFormat('vi-VN', { style: 'currency', currency: 'VND', maximumFractionDigits: 0 })

export default function SwimClassListTable({ items, loading, filtered, emptyDescription, onView, customer = false, onReset, onCreate }) {
  const actionLabel = item => item.status === 'Draft' ? 'Tiếp tục tạo lớp' : 'Quản lý lớp'
  const columns = [
    { title: 'Lớp học', key: 'name', width: 260, render: (_, item) => <div className="swim-class-list-name"><strong>{item.name}</strong></div> },
    { title: 'Trạng thái', dataIndex: 'status', width: 145, render: status => <SwimClassStatusTag status={status} /> },
    { title: 'Nhận đăng ký', key: 'registration', width: 250, render: (_, item) => <div className="swim-class-list-dates"><span>{formatVietnamTime(item.registrationStartAt)}</span><span>đến {formatVietnamTime(item.registrationEndAt)}</span></div> },
    { title: 'Học phí', dataIndex: 'fee', width: 130, render: fee => currency.format(fee) },
    { title: 'Buổi học', dataIndex: 'sessionCount', width: 100, render: count => count ?? 0 },
    { title: 'Thao tác', key: 'actions', width: 160, render: (_, item) => <Button icon={<EyeOutlined />} onClick={() => onView(item.id)} aria-label={`${actionLabel(item)} ${item.name}`}>{actionLabel(item)}</Button> },
  ]

  const emptyText = filtered ? 'Không có lớp phù hợp. Thử thay đổi bộ lọc.' : emptyDescription || 'Chưa có lớp học nào trong phạm vi của bạn.'
  const empty = <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={emptyText}>
    {filtered && onReset && <Button onClick={onReset}>Xóa bộ lọc</Button>}
    {!filtered && onCreate && <Button type="primary" onClick={onCreate}>Tạo lớp đầu tiên</Button>}
  </Empty>

  if (customer) return <Spin spinning={loading} tip="Đang tải lớp học...">
    {items.length === 0 ? empty : <div className="swim-class-catalog-grid">
      {items.map(item => <article className="swim-class-catalog-card" key={item.id}>
        <SwimClassStatusTag status={item.status} />
        <h3>{item.name}</h3>
        <dl>
          <div><dt>Học phí</dt><dd className="swim-class-catalog-fee">{currency.format(item.fee)}</dd></div>
          <div><dt>Số buổi học</dt><dd>{item.sessionCount ?? 0} buổi</dd></div>
          <div><dt>Nhận đăng ký đến</dt><dd>{formatVietnamTime(item.registrationEndAt)}</dd></div>
        </dl>
        <Button type="primary" block icon={<EyeOutlined />} onClick={() => onView(item.id)} aria-label={`Xem chi tiết lớp ${item.name}`}>Xem lịch & chi tiết lớp</Button>
      </article>)}
    </div>}
  </Spin>

  return <>
  <div className="swim-class-list-desktop"><Table
    rowKey="id"
    columns={columns}
    dataSource={items}
    loading={loading}
    pagination={false}
    scroll={{ x: 1030 }}
    locale={{ emptyText: empty }}
  /></div>
  <div className="swim-class-list-mobile" aria-busy={loading}>
    {loading ? <div className="swim-class-list-mobile-loading"><Spin tip="Đang tải lớp học..." /></div>
      : items.length === 0 ? empty
        : items.map(item => <article className="swim-class-list-card" key={item.id}>
          <div className="swim-class-list-card-heading"><h3>{item.name}</h3><SwimClassStatusTag status={item.status} /></div>
          <dl>
            <div><dt>Nhận đăng ký</dt><dd>{formatVietnamTime(item.registrationStartAt)}<br />đến {formatVietnamTime(item.registrationEndAt)}</dd></div>
            <div><dt>Học phí</dt><dd>{currency.format(item.fee)}</dd></div>
            <div><dt>Buổi học</dt><dd>{item.sessionCount ?? 0}</dd></div>
          </dl>
          <Button block icon={<EyeOutlined />} onClick={() => onView(item.id)} aria-label={`${actionLabel(item)} ${item.name}`}>{actionLabel(item)}</Button>
        </article>)}
  </div>
  </>
}
