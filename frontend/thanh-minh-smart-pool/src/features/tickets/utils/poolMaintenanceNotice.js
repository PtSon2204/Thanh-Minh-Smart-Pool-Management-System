export const POOL_MAINTENANCE_TITLE = 'Bể bơi đang tạm dừng hoạt động'
export const POOL_MAINTENANCE_MESSAGE =
  'Bể bơi hiện đang tạm dừng hoạt động. Mong quý khách thông cảm và ngày mai ghé qua nhé!'

export function showPoolMaintenanceModal(Modal) {
  Modal.warning({
    title: POOL_MAINTENANCE_TITLE,
    content: POOL_MAINTENANCE_MESSAGE,
    okText: 'Đã hiểu',
    centered: true,
  })
}
