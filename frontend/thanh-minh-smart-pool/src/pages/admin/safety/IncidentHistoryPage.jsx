import IncidentDetailsModal from '../../../features/safety/components/IncidentDetailsModal'
import { useState, useEffect, useCallback, useMemo } from 'react'
import {
  Alert,
  message,
  Table,
  Card,
  Row,
  Col,
  Input,
  Select,
  DatePicker,
  Button,
  Tag,
  Space,
  Typography,
} from 'antd'
import {
  ClockCircleOutlined,
  EyeOutlined,
  ReloadOutlined,
  SearchOutlined,
  EnvironmentOutlined,
  HistoryOutlined,
} from '@ant-design/icons'
import dayjs from 'dayjs'
import safetyAlertService from '../../../features/safety/services/safetyAlertService'
import { useIncidentEvents } from '../../../features/safety/hooks/useIncidentEvents'
import './IncidentHistoryPage.css'

const { Title, Text } = Typography
const { RangePicker } = DatePicker

const SOURCES = [
  { value: 'Tất cả', label: 'Tất cả nguồn' },
  { value: 'camera', label: 'Camera AI' },
  { value: 'lifeguard', label: 'Cứu hộ viên' },
]

export default function IncidentHistoryPage() {
  const [data, setData] = useState([])
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')
  const [totalCount, setTotalCount] = useState(0)
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(10)
  const [refreshKey, setRefreshKey] = useState(0)

  // Filters
  const [searchText, setSearchText] = useState('')
  const [selectedSource, setSelectedSource] = useState('Tất cả')
  const [dateRange, setDateRange] = useState(null)

  // Modal Chi tiết sự cố
  const [detailModalOpen, setDetailModalOpen] = useState(false)
  const [selectedIncident, setSelectedIncident] = useState(null)
  const [detailLoading, setDetailLoading] = useState(false)

  const triggerRefresh = useCallback(() => {
    setRefreshKey((k) => k + 1)
  }, [])

  // Fetch danh sách sự cố từ API
  useEffect(() => {
    let ignore = false

    const fetchData = async () => {
      setLoading(true)
      setError('')
      try {
        const params = {
          pageNumber: page,
          pageSize,
          search: searchText.trim() || undefined,
          sourceType: selectedSource !== 'Tất cả' ? selectedSource : undefined,
          fromDate: dateRange?.[0] ? dateRange[0].startOf('day').toISOString() : undefined,
          toDate: dateRange?.[1] ? dateRange[1].endOf('day').toISOString() : undefined,
        }

        const res = await safetyAlertService.getIncidents(params)
        if (!ignore && res) {
          const items = res.items || []
          setData(items)
          setTotalCount(res.totalCount || 0)
        }
      } catch (err) {
        if (!ignore) {
          setError(err.response?.data?.message || 'Không tải được lịch sử sự cố. Vui lòng thử lại.')
          setData([])
          setTotalCount(0)
        }
      } finally {
        if (!ignore) {
          setLoading(false)
        }
      }
    }

    void fetchData()

    return () => {
      ignore = true
    }
  }, [page, pageSize, searchText, selectedSource, dateRange, refreshKey])

  useIncidentEvents(triggerRefresh)

  // Mở modal xem chi tiết
  const handleOpenDetail = useCallback(async (record) => {
    setSelectedIncident(null)
    setDetailModalOpen(true)
    setDetailLoading(true)
    try {
      setSelectedIncident(await safetyAlertService.getIncidentById(record.id))
    } catch (err) {
      setDetailModalOpen(false)
      message.error(err.response?.data?.message || 'Không tải được chi tiết sự cố')
    } finally {
      setDetailLoading(false)
    }
  }, [])

  // Cấu hình các cột hiển thị trên bảng danh sách (chỉ giữ các trường đại diện)
  const columns = useMemo(
    () => [
      {
        title: 'Mã sự cố',
        dataIndex: 'incidentCode',
        key: 'incidentCode',
        width: 160,
        render: (code) => <span className="incident-code-badge">{code || 'INC-N/A'}</span>,
      },
      {
        title: 'Thời gian',
        dataIndex: 'incidentTime',
        key: 'incidentTime',
        width: 180,
        render: (time) => (
          <Space size={6}>
            <ClockCircleOutlined style={{ color: '#0284c7' }} />
            <span>{time ? dayjs(time).format('HH:mm DD/MM/YYYY') : '—'}</span>
          </Space>
        ),
      },
      {
        title: 'Khu vực',
        dataIndex: 'zone',
        key: 'zone',
        width: 150,
        render: (zone) => (
          <Tag color="cyan" icon={<EnvironmentOutlined />}>
            {zone || 'Chưa xác định'}
          </Tag>
        ),
      },
      {
        title: 'Thao tác',
        key: 'actions',
        width: 120,
        align: 'center',
        render: (_, record) => (
          <Button
            type="primary"
            ghost
            size="small"
            icon={<EyeOutlined />}
            onClick={() => handleOpenDetail(record)}
          >
            Chi tiết
          </Button>
        ),
      },
    ],
    [handleOpenDetail],
  )

  return (
    <div className="incident-history-page">
      {/* ── Tiêu đề trang ── */}
      <div className="incident-page-header">
        <div className="header-left">
          <div className="header-icon-box">
            <HistoryOutlined />
          </div>
          <div>
            <Title level={4} style={{ margin: 0, color: '#005f8e' }}>
              Lịch sử sự cố & Cảnh báo cứu hộ
            </Title>
            <Text type="secondary">
              Nhật ký lưu trữ tất cả sự cố từ Camera AI và Cứu hộ viên kích hoạt tại các khu vực bể bơi
            </Text>
          </div>
        </div>
        <Button
          icon={<ReloadOutlined />}
          onClick={triggerRefresh}
          loading={loading}
          style={{ borderColor: '#0077b6', color: '#005f8e' }}
        >
          Làm mới
        </Button>
      </div>

      {/* ── Bộ lọc tìm kiếm ── */}
      <Card className="incident-filter-card" bordered={false}>
        <Row gutter={[12, 12]} align="middle">
          <Col xs={24} sm={12} xl={9}>
            <Input
              placeholder="Tìm theo mã sự cố, nội dung, người báo..."
              prefix={<SearchOutlined style={{ color: '#94a3b8' }} />}
              value={searchText}
              onChange={(e) => { setSearchText(e.target.value); setPage(1) }}
              onPressEnter={triggerRefresh}
              allowClear
            />
          </Col>
          <Col xs={12} sm={6} xl={5}>
            <Select
              value={selectedSource}
              onChange={value => { setSelectedSource(value); setPage(1) }}
              options={SOURCES}
              style={{ width: '100%' }}
            />
          </Col>
          <Col xs={24} sm={12} xl={5}>
            <RangePicker
              value={dateRange}
              onChange={value => { setDateRange(value); setPage(1) }}
              format="DD/MM/YYYY"
              placeholder={['Từ ngày', 'Đến ngày']}
              style={{ width: '100%' }}
            />
          </Col>
        </Row>
      </Card>

      {error && <Alert type="error" title={error} action={<Button onClick={triggerRefresh}>Thử lại</Button>} />}
      {/* ── Bảng danh sách lịch sử ── */}
      <Card className="incident-table-card" bordered={false}>
        <Table
          columns={columns}
          dataSource={data}
          rowKey={(r) => r.id}
          loading={loading}
          pagination={{
            responsive: true,
            current: page,
            pageSize,
            total: totalCount,
            showSizeChanger: true,
            pageSizeOptions: ['10', '20', '50'],
            onChange: (p, ps) => {
              setPage(p)
              setPageSize(ps)
            },
            showTotal: (total) => `Tổng cộng ${total} sự cố`,
          }}
          scroll={{ x: 800 }}
          className="incident-custom-table"
        />
      </Card>

      {/* ── Modal Xem Chi Tiết Sự Cố ── */}
      <IncidentDetailsModal incident={selectedIncident} open={detailModalOpen}
        loading={detailLoading} onClose={() => setDetailModalOpen(false)} />
    </div>
  )
}
