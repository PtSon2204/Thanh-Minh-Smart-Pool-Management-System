import { useState } from 'react'
import { Drawer, Button, Typography, Divider, Select, message, Modal, Alert } from 'antd'
import { DeleteOutlined, MinusOutlined, PlusOutlined, SendOutlined, ExclamationCircleOutlined } from '@ant-design/icons'
import { useCartStore, MAX_ENTRIES_PER_TICKET, MAX_QUANTITY_PER_ITEM, MAX_ORDER_AMOUNT } from '../store/cartStore'
import { useNavigate } from 'react-router-dom'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useVouchers } from '../../vouchers/hooks/useVouchers'
import { useVoucherClock } from '../../vouchers/hooks/useVoucherClock'
import { getVoucherDiscount, getVoucherError, VoucherStatus } from '../../vouchers/utils/voucherValidity'
import useOnlineTicketPayment from '../../payments/hooks/useOnlineTicketPayment'
import OnlineTicketPaymentModal from '../../payments/components/OnlineTicketPaymentModal'
import { poolAccessService } from '../../tickets/services/poolAccessService'
import StrictCountInput from '../../tickets/components/StrictCountInput'
import './CartDrawer.css'

const { Text, Title } = Typography

function getCheckoutErrorMessage(error) {
  const data = error?.response?.data
  if (typeof data?.message === 'string' && data.message.trim()) return data.message
  if (data?.errors && typeof data.errors === 'object') {
    const firstError = Object.values(data.errors).flat().find((msg) => typeof msg === 'string' && msg.trim())
    if (firstError) return firstError
  }
  const status = error?.response?.status
  if (status === 400) return 'Thông tin đơn hàng không hợp lệ. Vui lòng kiểm tra số lượng vé (1–60) và số lượt (1–60).'
  if (status === 401) return 'Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.'
  if (status === 403) return 'Bạn không có quyền thực hiện thanh toán.'
  if (status >= 500) return 'Hệ thống đang bận. Vui lòng thử lại sau.'
  if (typeof error?.message === 'string' && !/^Request failed with status code \d+$/i.test(error.message)) {
    return error.message
  }
  return 'Không thể tạo đơn thanh toán. Vui lòng thử lại.'
}

export default function CartDrawer() {
  const { isCartOpen, closeCart, items, removeFromCart, updateQuantity, updateRequestedEntries, removePurchasedItems } = useCartStore()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [selectedVoucherCode, setSelectedVoucherCode] = useState(null)

  const payment = useOnlineTicketPayment()

  const vouchersQuery = useVouchers({ status: VoucherStatus.ACTIVE, pageIndex: 1, pageSize: 100 }, { enabled: isCartOpen })
  const vouchers = vouchersQuery.data?.items || []
  const now = useVoucherClock(isCartOpen)

  const { data: liveStatus } = useQuery({
    queryKey: ['poolLiveStatus'],
    queryFn: poolAccessService.getLiveStatus,
    enabled: isCartOpen,
    refetchInterval: 30000,
  })

  const totalPrice = items.reduce((sum, item) => sum + item.price * (item.ticketCategory === 'VE_LUOT' ? (item.requestedEntries || 1) : 1) * item.quantity, 0)
  const totalQuantity = items.reduce((sum, item) => sum + item.quantity, 0)
  const totalEntriesInCart = items.reduce(
    (sum, item) => sum + (item.ticketCategory === 'VE_LUOT' ? (item.requestedEntries || 1) : 1) * item.quantity,
    0
  )

  const selectedVoucher = vouchers.find(v => v.code === selectedVoucherCode)
  const selectedVoucherError = selectedVoucherCode ? getVoucherError(selectedVoucher, totalPrice, now) : null
  const discountAmount = getVoucherDiscount(selectedVoucher, totalPrice, now)

  const finalPrice = Math.max(0, totalPrice - discountAmount)

  const executePayment = async () => {
    try {
      const payload = {
        items: items.map(i => ({
          ticketTypeId: i.id,
          quantity: i.quantity,
          requestedEntries: i.ticketCategory === 'VE_LUOT' ? (i.requestedEntries || 1) : null
        })),
        voucherCode: selectedVoucherCode || null
      }
      const order = await payment.start(payload) //chạy và call api checkout
      if (!order) return
      removePurchasedItems(order.items || [])
      setSelectedVoucherCode(null)
      queryClient.invalidateQueries({ queryKey: ['myOrders'] })
      queryClient.invalidateQueries({ queryKey: ['myOrderSummary'] })
      closeCart()
      navigate('/don-hang')
    } catch (error) {
      message.error(getCheckoutErrorMessage(error))
    }
  }

  const handleCheckout = async () => {
    if (payment.checkingOut) return //nếu bấm trùng 2 lần thanh toán

    const invalidItem = items.find((item) =>
      item.quantity < 1 ||
      item.quantity > MAX_QUANTITY_PER_ITEM ||
      (item.ticketCategory === 'VE_LUOT' &&
        ((item.requestedEntries || 1) < 1 || (item.requestedEntries || 1) > MAX_ENTRIES_PER_TICKET))
    )
    if (invalidItem) {
      message.error(`Số lượng mỗi loại vé và số lượt vào bể chỉ từ 1 đến ${MAX_ENTRIES_PER_TICKET}.`)
      return
    }

    if (totalPrice <= 0) {
      message.error('Tổng tiền đơn hàng phải lớn hơn 0 đ. Vui lòng kiểm tra lại giỏ hàng.')
      return
    }

    if (totalPrice > MAX_ORDER_AMOUNT) {
      message.error(
        `Tổng giá trị đơn hàng vượt quá giới hạn thanh toán cho phép (${new Intl.NumberFormat('vi-VN').format(MAX_ORDER_AMOUNT)} đ). Vui lòng giảm số lượng vé hoặc số lượt.`
      )
      return
    }

    if (liveStatus?.operationalStatus === 'Maintenance') {
      message.error(
        liveStatus?.statusReason
          ? `Bể bơi đang tạm dừng bảo trì: ${liveStatus.statusReason}. Tạm ngưng thanh toán vé.`
          : 'Bể bơi hiện đang tạm dừng hoạt động để bảo dưỡng an toàn. Vui lòng quay lại sau.'
      )
      return
    }

    if (selectedVoucherCode) {
      const error = getVoucherError(selectedVoucher, totalPrice)
      if (error) {
        message.error(error)
        setSelectedVoucherCode(null)
        vouchersQuery.refetch()
        return
      }
    }

    const currentSwimmers = liveStatus?.currentSwimmers || 0
    const maxCap = liveStatus?.maxCapacity || 100
    const isCrowded = liveStatus?.isCrowded || false
    const isBulkOrder = totalEntriesInCart >= 20
    const willExceedCapacity = currentSwimmers + totalEntriesInCart >= maxCap

    if (isBulkOrder || willExceedCapacity || isCrowded) {
      Modal.confirm({
        title: '⚠️ Cảnh báo mật độ bể bơi đông khách',
        icon: <ExclamationCircleOutlined style={{ color: '#f59e0b', fontSize: 22 }} />,
        content: (
          <div style={{ marginTop: 8 }}>
            <p style={{ color: '#334155', fontSize: 14 }}>
              Hiện tại bể bơi đang có <strong>{currentSwimmers} / {maxCap}</strong> khách trong bể.
            </p>
            <p style={{ color: '#475569', fontSize: 13, lineHeight: 1.5 }}>
              Tổng số lượng lượt vé trong giỏ ({totalEntriesInCart} lượt) là số lượng khá lớn hoặc có thể khiến bể bơi đạt ngưỡng đông khách, sẽ dẫn đến có trải nghiệm không tốt.
            </p>
            <p style={{ color: '#0284c7', fontSize: 13, fontWeight: 500 }}>
              Bạn có muốn tiếp tục tiến hành thanh toán đơn hàng này không?
            </p>
          </div>
        ),
        okText: 'Tiếp tục thanh toán',
        cancelText: 'Xem lại giỏ hàng',
        okButtonProps: { style: { backgroundColor: '#f59e0b', borderColor: '#f59e0b' } },
        onOk: executePayment //gọi hàm này checkout sau khi qua hết validate
      })
      return
    }

    await executePayment()
  }

  const completePayment = () => {
    payment.finish()
    queryClient.invalidateQueries({ queryKey: ['myTickets'] })
    queryClient.invalidateQueries({ queryKey: ['myOrders'] })
    queryClient.invalidateQueries({ queryKey: ['myOrderSummary'] })
  }

  const handleFinishPayment = () => {
    completePayment()
    closeCart()
    navigate('/the-cua-toi')
  }

  const handleClosePayment = () => {
    if (payment.order?.status === 'COMPLETED') completePayment()
    else if (payment.order?.status === 'CANCELLED') payment.finish()
    else payment.close()
  }

  const handleReturnToCart = () => {
    payment.finish()
    useCartStore.setState({ isCartOpen: true })
  }

  const validVouchers = vouchers.filter(v => !getVoucherError(v, totalPrice, now))

  return (
    <>
      <Drawer
        title={
          <div style={{ display: 'flex', alignItems: 'center', gap: '12px' }}>
            <div className="cart-drawer-icon">🛒</div>
            <div>
              <div style={{ fontWeight: 700, fontSize: '18px', color: '#002c8c' }}>Giỏ hàng của bạn</div>
              <div style={{ fontSize: '13px', color: '#666', fontWeight: 400 }}>{totalQuantity} sản phẩm trong giỏ</div>
            </div>
          </div>
        }
        placement="right"
        onClose={closeCart}
        open={isCartOpen}
        width={400}
        className="custom-cart-drawer"
      >
        {liveStatus?.operationalStatus === 'Maintenance' && (
          <Alert
            type="error"
            showIcon
            message="Bể bơi đang tạm dừng hoạt động"
            description={liveStatus.statusReason || 'Hệ thống tạm ngưng thanh toán vé cho đến khi hoàn tất xử lý kỹ thuật/bảo trì.'}
            style={{ margin: '12px', borderRadius: '8px' }}
          />
        )}
        <div className="cart-items-container">
          {items.length === 0 ? (
            <div className="empty-cart">
              <Text type="secondary">Giỏ hàng trống.</Text>
            </div>
          ) : (
            items.map((item) => (
              <div key={item.id} className="cart-item">
                <div className="cart-item-details">
                  <div className="cart-item-header">
                    <Text strong className="cart-item-title">{item.name}</Text>
                    <Button type="text" icon={<DeleteOutlined />} onClick={() => removeFromCart(item.id)} size="small" danger />
                  </div>
                  {item.ticketCategory === 'VE_LUOT' && (
                    <div style={{ margin: '6px 0', padding: '8px 10px', background: '#f0fdfa', borderRadius: '6px', border: '1px solid #ccfbf1' }}>
                      <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 8, marginBottom: 4 }}>
                        <div style={{ display: 'flex', flexDirection: 'column', lineHeight: 1.25 }}>
                          <span style={{ fontSize: '12px', color: '#0f766e', fontWeight: 600 }}>Số lượt vào bể / vé</span>
                          <span style={{ fontSize: '11px', color: '#64748b' }}>Tối đa {MAX_ENTRIES_PER_TICKET} lượt/vé</span>
                        </div>
                        <StrictCountInput
                          min={1}
                          max={MAX_ENTRIES_PER_TICKET}
                          value={item.requestedEntries || 1}
                          onChange={(val) => updateRequestedEntries(item.id, val)}
                          size="small"
                          style={{ width: '75px' }}
                          ariaLabel="Số lượt vào bể trên mỗi vé"
                        />
                      </div>
                      <div style={{ fontSize: '11px', color: (item.requestedEntries || 1) > 1 ? '#0d9488' : '#d97706' }}>
                        {(item.requestedEntries || 1) > 1
                          ? '✓ Hiệu lực 90 ngày (tối đa 3 tháng) kể từ lúc mua'
                          : '⏱ Hiệu lực 24h kể từ lúc mua'}
                      </div>
                    </div>
                  )}
                  <div className="cart-item-footer">
                    <div style={{ display: 'flex', flexDirection: 'column' }}>
                      <Text strong style={{ color: '#0088cc', fontSize: '15px' }}>
                        {new Intl.NumberFormat('vi-VN').format(item.price * (item.ticketCategory === 'VE_LUOT' ? (item.requestedEntries || 1) : 1) * item.quantity)} đ
                      </Text>
                      {item.ticketCategory === 'VE_LUOT' && (
                        <span style={{ fontSize: '11px', color: '#64748b' }}>
                          {item.quantity} mã vé QR · {item.requestedEntries || 1} lượt/vé
                          {(item.requestedEntries || 1) > 1
                            ? ` (${new Intl.NumberFormat('vi-VN').format(item.price)} đ × ${item.requestedEntries || 1})`
                            : ''}
                        </span>
                      )}
                    </div>
                    <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
                      <span style={{ fontSize: '11px', color: '#64748b', fontWeight: 500 }}>Số vé:</span>
                      <div className="quantity-control">
                        <button
                          type="button"
                          onClick={() => updateQuantity(item.id, -1)}
                          disabled={item.quantity <= 1}
                          aria-label="Giảm số lượng vé"
                        >
                          <MinusOutlined style={{ fontSize: 10 }} />
                        </button>
                        <span>{item.quantity}</span>
                        <button
                          type="button"
                          onClick={() => updateQuantity(item.id, 1)}
                          disabled={item.quantity >= MAX_QUANTITY_PER_ITEM}
                          aria-label="Tăng số lượng vé"
                        >
                          <PlusOutlined style={{ fontSize: 10 }} />
                        </button>
                      </div>
                    </div>
                  </div>
                </div>
              </div>
            ))
          )}
        </div>

        {items.length > 0 && (
          <div className="cart-summary">
            <Divider style={{ margin: '16px 0' }} />
            
            <div style={{ marginBottom: '16px' }}>
              <Text strong style={{ display: 'block', marginBottom: '8px' }}>Mã giảm giá:</Text>
              <Select
                allowClear
                placeholder="Chọn mã giảm giá"
                notFoundContent="Hiện không có mã giảm giá nào"
                style={{ width: '100%' }}
                value={selectedVoucherError ? null : selectedVoucherCode}
                onChange={setSelectedVoucherCode}
                loading={vouchersQuery.isFetching}
                options={validVouchers.map(v => ({
                  value: v.code,
                  label: `${v.code} - Giảm ${v.discountType === 'PERCENTAGE' ? v.discountValue + '%' : new Intl.NumberFormat('vi-VN').format(v.discountValue) + 'đ'}`
                }))}
              />
              {selectedVoucherError && <Text type="danger">{selectedVoucherError}</Text>}
            </div>

            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '8px' }}>
              <Text style={{ color: '#666' }}>Tạm tính:</Text>
              <Text>{new Intl.NumberFormat('vi-VN').format(totalPrice)} đ</Text>
            </div>

            {discountAmount > 0 && (
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '8px' }}>
                <Text style={{ color: '#52c41a' }}>Giảm giá:</Text>
                <Text style={{ color: '#52c41a' }}>- {new Intl.NumberFormat('vi-VN').format(discountAmount)} đ</Text>
              </div>
            )}

            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '16px', marginTop: '8px' }}>
              <Text style={{ fontSize: '16px', color: '#666', fontWeight: 600 }}>Tổng tiền:</Text>
              <Title level={4} style={{ margin: 0, color: '#f97316' }}>
                {new Intl.NumberFormat('vi-VN').format(finalPrice)} đ
              </Title>
            </div>
            {liveStatus?.isCrowded && (
              <div style={{ marginBottom: 12, padding: '8px 12px', background: '#fffbeb', border: '1px solid #fef3c7', borderRadius: '6px', fontSize: '12px', color: '#b45309' }}>
                ⚠️ Bể bơi hiện đang khá đông ({liveStatus.currentSwimmers}/{liveStatus.maxCapacity} người).
              </div>
            )}
            <Button 
              type="primary" 
              size="large" 
              block 
              icon={<SendOutlined />}  
              onClick={handleCheckout} 
              loading={payment.checkingOut}
              disabled={liveStatus?.operationalStatus === 'Maintenance'}
              className="checkout-btn"
            >
              {liveStatus?.operationalStatus === 'Maintenance' ? 'Tạm ngưng thanh toán' : 'Thanh toán ngay'}
            </Button>
            <div style={{ textAlign: 'center', marginTop: '12px' }}>
              <Text type="secondary" style={{ fontSize: '12px' }}>
                <span style={{ color: '#52c41a' }}>✓</span> Giao dịch an toàn • Hỗ trợ 24/7
              </Text>
            </div>
          </div>
        )}
      </Drawer>

      <OnlineTicketPaymentModal payment={payment} onClose={handleClosePayment}
        onFinish={handleFinishPayment} onReturnToCart={handleReturnToCart} />
    </>
  )
}
