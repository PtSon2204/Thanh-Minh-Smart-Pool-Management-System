export function classAvailability(swimClass, now = Date.now()) {
  if (swimClass.status === 'Draft') return { kind: 'draft', text: 'Lớp đang là bản nháp và chưa mở đăng ký.' }
  if (swimClass.status === 'Active') return { kind: 'closed', text: 'Thời gian nhận đăng ký đã kết thúc.' }
  if (swimClass.status === 'Completed') return { kind: 'completed', text: 'Lớp đã kết thúc. Bạn có thể xem lại thông tin và lịch học.' }
  if (swimClass.status !== 'Registering') return { kind: 'inactive', text: 'Lớp hiện không còn hoạt động.' }
  if (now < Date.parse(swimClass.registrationStartAt)) return { kind: 'upcoming', text: 'Chưa đến thời gian nhận đăng ký.' }
  if (now >= Date.parse(swimClass.registrationEndAt)) return { kind: 'closed', text: 'Thời gian nhận đăng ký đã kết thúc.' }
  if (!swimClass.sessions?.some(session => session.status === 'Scheduled' && Date.parse(session.startsAt) > now)) {
    return { kind: 'no-sessions', text: 'Lớp không còn buổi học sắp tới để đăng ký.' }
  }
  if (swimClass.confirmedStudentCount >= swimClass.capacity) return { kind: 'full', text: 'Lớp đã đủ số học viên.' }
  return { kind: 'open', text: 'Lớp đang trong thời gian nhận đăng ký.' }
}

export function canActivateClass(swimClass, now = Date.now()) {
  if (swimClass.status !== 'Draft') return false
  const starts = swimClass.sessions
    .filter(session => session.status === 'Scheduled' && Date.parse(session.startsAt) > now)
    .map(session => Date.parse(session.startsAt))
  return starts.length > 0 && Date.parse(swimClass.registrationEndAt) <= Math.min(...starts)
}
