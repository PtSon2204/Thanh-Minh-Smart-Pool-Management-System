import { useState, useEffect, useMemo } from 'react'
import {
  Table,
  Button,
  Space,
  Typography,
  Card,
  Input,
  Row,
  Col,
  Tooltip,
  Tag,
  message,
} from 'antd'
import {
  QrcodeOutlined,
  ReloadOutlined,
  SearchOutlined,
  ClockCircleOutlined,
  PrinterOutlined,
  CreditCardOutlined,
} from '@ant-design/icons'
import dayjs from 'dayjs'
import { usePayments } from '../../../features/payments/hooks/usePayments'
import { useOrderStatus } from '../../../features/tickets/hooks/useSellOfflineTicket'
import OnlineTicketPaymentModal from '../../../features/payments/components/OnlineTicketPaymentModal'
import './WaitingInvoicesPage.css'

const { Title, Text } = Typography

const formatCurrency = (val) => {
  if (val === null || val === undefined) return '0 ₫'
  return new Intl.NumberFormat('vi-VN').format(val) + ' ₫'
}

export default function WaitingInvoicesPage() {
  const [pageIndex, setPageIndex] = useState(1)
  const [pageSize, setPageSize] = useState(10)
  const [search, setSearch] = useState('')
  const [now, setNow] = useState(() => Date.now())

  // Modal tiếp tục thanh toán
  const [activeRecord, setActiveRecord] = useState(null)
  const [qrModalOpen, setQrModalOpen] = useState(false)

  // Real-time ticking for countdowns
  useEffect(() => {
    const timer = setInterval(() => {
      setNow(Date.now())
    }, 1000)
    return () => clearInterval(timer)
  }, [])

  const queryParams = {
    pageIndex,
    pageSize,
    status: 'PENDING',
    search: search.trim() || undefined,
  }

  const { data, isLoading, refetch } = usePayments(queryParams)

  // Lọc chỉ hiển thị những giao dịch chưa hết hạn 5 phút
  const activeItems = useMemo(() => {
    return (data?.items || []).filter((record) => {
      const createdMs = record.createdAt
        ? new Date(record.createdAt).getTime()
        : new Date(record.paymentTime).getTime()
      const expiresMs = record.expiresAtUtc
        ? new Date(record.expiresAtUtc).getTime()
        : createdMs + 5 * 60 * 1000
      return expiresMs > now
    })
  }, [data?.items, now])

  // Tự động refetch khi có giao dịch hết hạn để backend cập nhật FAILED
  useEffect(() => {
    const hasExpired = (data?.items || []).some((record) => {
      const createdMs = record.createdAt
        ? new Date(record.createdAt).getTime()
        : new Date(record.paymentTime).getTime()
      const expiresMs = record.expiresAtUtc
        ? new Date(record.expiresAtUtc).getTime()
        : createdMs + 5 * 60 * 1000
      return expiresMs <= now
    })
    if (hasExpired) {
      refetch()
    }
  }, [data?.items, now, refetch])

  // Polling order status khi modal QR đang mở
  const activeOrderId = activeRecord?.orderId
  const { data: orderStatusData, isLoading: isOrderStatusLoading, error: orderStatusError, refetch: refetchOrderStatus, isFetching: isOrderStatusFetching } = useOrderStatus(activeOrderId, {
    refetchInterval: (query) => {
      if (!qrModalOpen || !activeOrderId) return false
      const currentStatus = query?.state?.data?.status
      if (currentStatus === 'COMPLETED' || currentStatus === 'CANCELLED' || currentStatus === 'FAILED') return false
      return 3000
    },
    enabled: Boolean(qrModalOpen && activeOrderId),
  })

  // Tính countdown cho active record trong modal
  const activeCreatedMs = activeRecord
    ? (activeRecord.createdAt ? new Date(activeRecord.createdAt).getTime() : new Date(activeRecord.paymentTime).getTime())
    : 0
  const activeExpiresMs = orderStatusData?.expiresAtUtc
    ? new Date(orderStatusData.expiresAtUtc).getTime()
    : activeRecord?.expiresAtUtc
      ? new Date(activeRecord.expiresAtUtc).getTime()
      : activeCreatedMs + 5 * 60 * 1000
  const activeSecondsLeft = Math.max(0, Math.floor((activeExpiresMs - now) / 1000))

  const orderStatus = orderStatusData?.status

  // Theo dõi khi đơn hàng hoàn thành hoặc bị hết hạn trong modal
  useEffect(() => {
    if (!qrModalOpen || !orderStatus) return

    if (orderStatus === 'COMPLETED') {
      message.success('Thanh toán thành công!')
      refetch()
    } else if (orderStatus === 'CANCELLED' || orderStatus === 'FAILED') {
      message.error('Giao dịch đã tự động hết hạn sau 5 phút.')
      refetch()
    }
  }, [orderStatus, qrModalOpen, refetch])

  // Xử lý mở modal tiếp tục thanh toán
  const handleOpenPayment = (record) => {
    const createdMs = record.createdAt
      ? new Date(record.createdAt).getTime()
      : new Date(record.paymentTime).getTime()
    const expiresMs = record.expiresAtUtc
      ? new Date(record.expiresAtUtc).getTime()
      : createdMs + 5 * 60 * 1000
    if (expiresMs <= Date.now()) {
      message.error('Giao dịch đã hết hạn thanh toán và đã được chuyển vào lịch sử với trạng thái hủy.')
      refetch()
      return
    }
    setActiveRecord(record)
    setQrModalOpen(true)
  }

  // Xử lý đóng modal
  const handleCloseModal = () => {
    setQrModalOpen(false)
    setActiveRecord(null)
  }

  const columns = [
    {
      title: 'Mã HĐ / Ref',
      key: 'invoiceCode',
      width: 170,
      render: (_, record) => (
        <Space direction="vertical" size={2}>
          <span className="invoice-pill">{record.invoiceCode}</span>
          {record.transactionRef && (
            <Tag color="blue" style={{ fontSize: '11px', fontFamily: 'monospace' }}>
              Ref: {record.transactionRef}
            </Tag>
          )}
          <Text type="secondary" style={{ fontSize: '12px' }}>
            {record.paymentTime ? dayjs(record.paymentTime).format('DD/MM/YYYY HH:mm') : '---'}
          </Text>
        </Space>
      ),
    },
    {
      title: 'Khách hàng',
      key: 'customer',
      width: 180,
      render: (_, record) => (
        <Space direction="vertical" size={1}>
          <Text strong style={{ color: '#0f172a' }}>
            {record.customerName || 'Khách vãng lai'}
          </Text>
          {record.customerPhone ? (
            <Text type="secondary" style={{ fontSize: '12px' }}>
              {record.customerPhone}
            </Text>
          ) : (
            <Text type="secondary" style={{ fontSize: '11px', fontStyle: 'italic' }}>
              Mua tại quầy
            </Text>
          )}
        </Space>
      ),
    },
    {
      title: 'Loại vé / Chi tiết',
      dataIndex: 'itemsSummary',
      key: 'itemsSummary',
      width: 240,
      render: (itemsSummary) => (
        <Tooltip title={itemsSummary}>
          <Text ellipsis style={{ maxWidth: 230, color: '#334155', fontWeight: 500 }}>
            {itemsSummary || 'Vé bơi tiêu chuẩn'}
          </Text>
        </Tooltip>
      ),
    },
    {
      title: 'Phương thức',
      dataIndex: 'paymentMethod',
      key: 'paymentMethod',
      width: 140,
      render: () => (
        <span className="method-pill method-transfer">
          <CreditCardOutlined />
          <span>Chuyển khoản QR</span>
        </span>
      ),
    },
    {
      title: 'Số tiền',
      dataIndex: 'amount',
      key: 'amount',
      width: 130,
      render: (amount) => (
        <Text strong style={{ color: '#0077b6', fontSize: '15px' }}>
          {formatCurrency(amount)}
        </Text>
      ),
    },
    {
      title: 'Thời gian còn lại',
      key: 'countdown',
      width: 150,
      render: (_, record) => {
        const createdMs = record.createdAt
          ? new Date(record.createdAt).getTime()
          : new Date(record.paymentTime).getTime()
        const expiresMs = record.expiresAtUtc
          ? new Date(record.expiresAtUtc).getTime()
          : createdMs + 5 * 60 * 1000
        const secondsLeft = Math.max(0, Math.floor((expiresMs - now) / 1000))
        const minutes = Math.floor(secondsLeft / 60)
        const seconds = secondsLeft % 60
        const isUrgent = secondsLeft < 120 && secondsLeft > 0
        const isExpired = secondsLeft <= 0

        if (isExpired) {
          return <Tag color="error">Đã hết hạn (5p)</Tag>
        }

        return (
          <Tag
            color={isUrgent ? 'warning' : 'processing'}
            icon={<ClockCircleOutlined />}
            style={{ fontWeight: 600, fontSize: '13px', padding: '4px 8px' }}
          >
            Còn {String(minutes).padStart(2, '0')}:{String(seconds).padStart(2, '0')}
          </Tag>
        )
      },
    },
    {
      title: 'Hành động',
      key: 'action',
      width: 170,
      align: 'center',
      render: (_, record) => {
        const createdMs = record.createdAt
          ? new Date(record.createdAt).getTime()
          : new Date(record.paymentTime).getTime()
        const expiresMs = record.expiresAtUtc
          ? new Date(record.expiresAtUtc).getTime()
          : createdMs + 5 * 60 * 1000
        const isExpired = expiresMs <= now

        if (isExpired) {
          return (
            <Tag color="default" style={{ fontSize: '12px' }}>
              Đã hết hạn
            </Tag>
          )
        }

        return (
          <Button
            type="primary"
            icon={<QrcodeOutlined />}
            size="middle"
            className="action-btn-pay"
            onClick={() => handleOpenPayment(record)}
          >
            Tiếp tục thanh toán
          </Button>
        )
      },
    },
  ]

  return (
    <div className="waiting-invoices-page">
      {/* 1. Ocean Hero Banner */}
      <section className="waiting-hero">
        <div className="waiting-hero-content">
          <span className="waiting-eyebrow">QUẢN LÝ GIAO DỊCH ĐANG CHỜ</span>
          <Title level={2} className="waiting-hero-title">
            Hàng chờ thanh toán
          </Title>
        </div>
        <div className="waiting-hero-icon">
          <ClockCircleOutlined />
        </div>
      </section>

      {/* 2. Filter & Action Card */}
      <Card className="waiting-filter-card" size="small">
        <Row gutter={[12, 12]} align="middle" justify="space-between">
          <Col xs={24} sm={16} md={12}>
            <Input
              placeholder="Tìm theo tên khách, SĐT, mã ref đơn hàng..."
              prefix={<SearchOutlined style={{ color: '#94a3b8' }} />}
              value={search}
              allowClear
              onChange={(e) => {
                setSearch(e.target.value)
                setPageIndex(1)
              }}
            />
          </Col>
          <Col xs={24} sm={8} md={6} style={{ textAlign: 'right' }}>
            <Button
              icon={<ReloadOutlined />}
              onClick={() => refetch()}
              loading={isLoading}
            >
              Làm mới danh sách
            </Button>
          </Col>
        </Row>
      </Card>

      {/* 4. Table */}
      <Card className="waiting-table-card">
        <Table
          rowKey="paymentId"
          columns={columns}
          dataSource={activeItems}
          loading={isLoading}
          pagination={{
            current: pageIndex,
            pageSize,
            total: activeItems.length,
            showSizeChanger: true,
            pageSizeOptions: ['10', '20', '50'],
            onChange: (p, s) => {
              setPageIndex(p)
              setPageSize(s)
            },
            showTotal: (total) => `Tổng số ${total} giao dịch đang chờ`,
          }}
          locale={{ emptyText: 'Không có giao dịch nào đang chờ thanh toán.' }}
        />
      </Card>

      {/* 5. Modal Tiếp tục thanh toán */}
      <OnlineTicketPaymentModal
        payment={{
          open: qrModalOpen,
          order: orderStatusData,
          loading: isOrderStatusLoading,
          error: orderStatusError,
          secondsLeft: activeSecondsLeft,
          refresh: refetchOrderStatus,
          refreshing: isOrderStatusFetching,
        }}
        onClose={handleCloseModal}
        maskClosable={false}
        completedSubTitle="Giao dịch đã được hệ thống ghi nhận và chuyển vào Lịch sử thanh toán."
        completedExtra={
          <Space size={12}>
            <Button
              type="primary"
              icon={<PrinterOutlined />}
              onClick={() => {
                window.open(`/admin/payments/invoices/${activeRecord?.paymentId}/print`, '_blank')
              }}
            >
              In hóa đơn điện tử
            </Button>
            <Button onClick={handleCloseModal}>Đóng</Button>
          </Space>
        }
        expiredExtra={
          <Button type="primary" onClick={handleCloseModal}>
            Đóng
          </Button>
        }
      />
    </div>
  )
}
