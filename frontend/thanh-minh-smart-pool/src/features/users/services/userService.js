import apiClient from '../../../services/apiClient'

const BASE = '/api/users'

const userService = {
  getAll: (params) => apiClient.get(BASE, { params }).then((response) => response.data),
  getById: (id) => apiClient.get(`${BASE}/${id}`).then((response) => response.data),
  getRentals: (id, params, signal) => apiClient.get(`${BASE}/${id}/rentals`, { params, signal }).then((response) => response.data),
  getClassContact: (userId, classId, signal) => apiClient.get(`${BASE}/${userId}/class-contact`, {
    params: { classId }, signal,
  }).then((response) => response.data),
  create: (data) => apiClient.post(BASE, data).then((response) => response.data),
  update: (id, data) => apiClient.put(`${BASE}/${id}`, data).then((response) => response.data),
  changeRole: (id, role) => apiClient.patch(`${BASE}/${id}/role`, { role }).then((response) => response.data),
  changeStatus: (id, status) => apiClient.patch(`${BASE}/${id}/status`, { status }).then((response) => response.data),
  revokeCoach: (id, reason) => apiClient.post(`${BASE}/${id}/coach-access/revoke`, { reason }).then((response) => response.data),
}

export default userService
