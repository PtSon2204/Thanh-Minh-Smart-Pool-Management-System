import { useEffect, useState } from 'react'
import { Alert, Button, ConfigProvider, Pagination } from 'antd'
import { CalendarOutlined, CompassOutlined, PlusOutlined, ReloadOutlined, TeamOutlined } from '@ant-design/icons'
import { useLocation, useNavigate } from 'react-router-dom'
import { useAuthStore } from '../../auth/store/authStore'
import { hasSessionRole } from '../../auth/utils/sessionRoles'
import { useSwimClasses } from '../hooks/useSwimClasses'
import SwimClassListFilters from './SwimClassListFilters'
import SwimClassListTable from './SwimClassListTable'
import '../styles/swimClassList.css'

export default function SwimClassListView() {
  const session = useAuthStore(state => state.session)
  const navigate = useNavigate()
  const location = useLocation()
  const role = location.pathname.startsWith('/coach/classes') ? 'COACH' : 'CUSTOMER'
  const isCustomer = Boolean(session?.id && hasSessionRole(session, 'CUSTOMER'))
  const scope = role === 'COACH' ? 'coach' : isCustomer ? 'customer' : 'public'
  const [search, setSearch] = useState('')
  const [params, setParams] = useState({ searchTerm: '', status: undefined, pageIndex: 1, pageSize: 10 })
  const list = useSwimClasses({ ...params, scope, registrationOpenNow: role === 'CUSTOMER' }, session?.id)
  const filtered = Boolean(params.searchTerm || params.status)

  useEffect(() => {
    const timer = setTimeout(() => {
      const term = search.trim()
      setParams(previous => previous.searchTerm === term ? previous : { ...previous, searchTerm: term, pageIndex: 1 })
    }, 350)
    return () => clearTimeout(timer)
  }, [search])

  function resetFilters() {
    setSearch('')
    setParams(previous => ({ ...previous, searchTerm: '', status: undefined, pageIndex: 1 }))
  }

  const title = role === 'COACH' ? 'Lớp dạy của tôi' : 'Tìm lớp học bơi'
  const intro = role === 'COACH' ? 'Tạo lớp, sắp lịch và theo dõi các lớp bạn phụ trách.'
    : 'Khám phá các lớp học bơi đang nhận đăng ký.'
  const steps = role === 'COACH' ? [
    ['Tạo thông tin lớp', 'Lưu bản nháp để tiếp tục sắp lịch.'],
    ['Lưu lịch & mở tuyển sinh', 'Kiểm tra các buổi học trước khi mở lớp.'],
    ['Duyệt học viên & điểm danh', 'Vào từng lớp để quản lý học viên và buổi học.'],
  ] : [
    ['Chọn lớp phù hợp', 'Xem học phí, lịch học và huấn luyện viên.'],
    ['Gửi yêu cầu tham gia', 'Chỗ học được xác nhận khi huấn luyện viên duyệt.'],
    ['Theo dõi lớp của tôi', 'Xem kết quả đăng ký, lịch học và nhận xét.'],
  ]

  return <ConfigProvider theme={{ token: { colorPrimary: '#0077b6', colorInfo: '#0077b6', borderRadius: 8 } }}>
    <div className={`swim-class-list-page${role === 'CUSTOMER' ? ' swim-class-list-page--customer' : ' swim-class-list-page--coach'}`}>
      <header className="swim-class-list-header">
        <div className="swim-class-list-heading"><span className="swim-class-list-icon">{role === 'COACH' ? <TeamOutlined /> : <CompassOutlined />}</span><div>
          <small>{role === 'COACH' ? 'GÓC HUẤN LUYỆN VIÊN' : 'KHÁM PHÁ LỚP HỌC'}</small>
          <h1>{title}</h1><p>{intro}</p>
        </div></div>
        {role === 'COACH' && <Button type="primary" size="large" icon={<PlusOutlined />} onClick={() => navigate('/coach/classes/create')}>Tạo lớp</Button>}
        {role === 'CUSTOMER' && isCustomer && <Button icon={<CalendarOutlined />} onClick={() => navigate('/lop-hoc-cua-toi')}>Lớp học của tôi</Button>}
      </header>

      <ol className="swim-class-flow-guide" aria-label={role === 'COACH' ? 'Các bước quản lý lớp học' : 'Các bước tham gia lớp học'}>
        {steps.map(([label, description], index) => <li key={label}>
          <span aria-hidden="true">{index + 1}</span>
          <div><strong>{label}</strong><p>{description}</p></div>
        </li>)}
      </ol>

      <section className="swim-class-list-panel" aria-label="Danh sách lớp dạy bơi" aria-busy={list.isFetching}>
        <SwimClassListFilters search={search} status={params.status} showStatus={role === 'COACH'}
          onSearchChange={setSearch}
          onStatusChange={status => setParams(previous => ({ ...previous, status, pageIndex: 1 }))}
          onReset={resetFilters} />
        <div className="swim-class-list-panel-heading">
          <h2>Danh sách lớp {list.data && !list.isError && <span className="swim-class-list-count">{list.data.totalCount.toLocaleString('vi-VN')}</span>}</h2>
          <Button type="text" icon={<ReloadOutlined spin={list.isFetching} />} disabled={list.isFetching} onClick={() => list.refetch()}>Làm mới</Button>
        </div>
        {list.isError ? <Alert type="error" showIcon title={list.error?.response?.status === 403 ? 'Bạn không có quyền xem danh sách lớp.' : 'Không thể tải danh sách lớp.'} action={<Button onClick={() => list.refetch()}>Thử lại</Button>} />
          : <>
            <SwimClassListTable items={list.data?.items || []} loading={list.isFetching} filtered={filtered} customer={role === 'CUSTOMER'}
              emptyDescription={role === 'CUSTOMER' ? 'Hiện chưa có lớp nào đang nhận đăng ký.' : undefined}
              onReset={resetFilters} onCreate={role === 'COACH' ? () => navigate('/coach/classes/create') : undefined}
              onView={classId => navigate(role === 'COACH' ? `/coach/classes/${classId}` : `/lop-hoc/${classId}`)} />
            <div className="swim-class-list-pagination">
              <Pagination current={params.pageIndex} pageSize={params.pageSize} total={list.data?.totalCount || 0} showSizeChanger pageSizeOptions={[10, 20, 50, 100]}
                showTotal={total => `${total.toLocaleString('vi-VN')} lớp`}
                onChange={(pageIndex, pageSize) => setParams(previous => ({ ...previous, pageIndex: pageSize === previous.pageSize ? pageIndex : 1, pageSize }))} />
            </div>
          </>}
      </section>
    </div>
  </ConfigProvider>
}
