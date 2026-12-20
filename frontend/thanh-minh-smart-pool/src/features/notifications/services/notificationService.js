import apiClient from '../../../services/apiClient';

const BASE = '/api/v1/notifications';

export const notificationService = {
  /**
   * Lấy danh sách thông báo
   * @param {Object} params - { page, pageSize, type, isRead }
   */
  getNotifications: (params = {}) =>
    apiClient.get(BASE, { params }).then((res) => res.data),

  /**
   * Đánh dấu đã đọc
   * @param {string} id - notification ID
   */
  markAsRead: (id) =>
    apiClient.patch(`${BASE}/${id}/read`).then((res) => res.data),

  getMine: (params = {}) =>
    apiClient.get(`${BASE}/mine`, { params }).then((res) => res.data),

  markMineAsRead: (id) =>
    apiClient.patch(`${BASE}/mine/${id}/read`).then((res) => res.data),

  /**
   * Tạo thông báo mới (internal / test)
   */
  createNotification: (data) =>
    apiClient.post(BASE, data).then((res) => res.data),

  /**
   * Gửi email thông báo tự động tới khách hàng
   * @param {Object} data - { toEmail, recipientName, subject, templateType, content, metadata }
   */
  sendEmailNotification: (data) =>
    apiClient.post(`${BASE}/email/send`, data).then((res) => res.data),

  /**
   * Xem trước nội dung HTML mẫu email
   */
  previewEmail: (data) =>
    apiClient.post(`${BASE}/email/preview`, data, { responseType: 'text' }).then((res) => res.data),

  /**
   * Lấy lịch sử email đã gửi
   */
  getEmailHistory: (limit = 50) =>
    apiClient.get(`${BASE}/email/history`, { params: { limit } }).then((res) => res.data),

  /**
   * Khách hàng gửi tin nhắn liên hệ từ trang Liên hệ (public)
   */
  submitContact: (data) =>
    apiClient.post(`${BASE}/contact`, data).then((res) => res.data),

  /**
   * Admin lấy danh sách tin nhắn liên hệ của khách hàng
   */
  getCustomerContacts: (params = {}) =>
    apiClient.get(`${BASE}/contacts`, { params }).then((res) => res.data),

  /**
   * Admin phản hồi tin nhắn liên hệ của khách hàng qua email
   */
  replyCustomerContact: (id, data) =>
    apiClient.post(`${BASE}/contacts/${id}/reply`, data).then((res) => res.data),
};
