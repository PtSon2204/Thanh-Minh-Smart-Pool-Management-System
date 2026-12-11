export function classRegistrationAcceptanceError(sessions = [], now = Date.now()) {
  const starts = sessions
    .filter(session => session.status !== 'Cancelled')
    .map(session => Date.parse(session.startsAt))
  if (!starts.length || starts.some(start => !Number.isFinite(start))) {
    return 'Lớp không còn buổi học sắp tới.'
  }
  if (now >= Math.min(...starts)) {
    return 'Buổi học đầu tiên đã bắt đầu, không thể chấp nhận thêm học viên. Bạn vẫn có thể từ chối yêu cầu đang chờ.'
  }
  return null
}
