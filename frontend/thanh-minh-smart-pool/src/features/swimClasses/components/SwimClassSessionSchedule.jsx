import { useState } from 'react'
import { CalendarOutlined, CheckSquareOutlined, EditOutlined, LeftOutlined, MoreOutlined, RightOutlined, StopOutlined, UnorderedListOutlined, UserOutlined } from '@ant-design/icons'
import { Button, Dropdown, Empty, Select, Tag } from 'antd'
import { recommendedWeekStart, sessionTimeRange, shiftWeek, weekDays, weekRangeLabel, weekStartFor } from '../utils/classTimetable'
import { formatVietnamTime } from '../utils/classSchedule'

const sessionStatus = {
  Scheduled: { label: 'Đã lên lịch', color: 'processing' },
  Cancelled: { label: 'Đã hủy', color: 'error' },
  Completed: { label: 'Đã hoàn tất', color: 'success' },
}

export default function SwimClassSessionSchedule({ sessions, now, onEditSession, onCancelSession, onViewAttendance, attendanceCoachUserId, classStatus, actions, enableFilters = false }) {
  const isCoachView = Boolean(onViewAttendance)
  const showFilters = isCoachView || enableFilters
  const [filter, setFilter] = useState(() => showFilters && sessions.some(item => item.status === 'Scheduled' && Date.parse(item.endsAt) > now) ? 'upcoming' : 'all')
  const [visibleWeek, setVisibleWeek] = useState(() => recommendedWeekStart(sessions, now))
  const [view, setView] = useState('list')

  function sessionsForFilter(value) {
    return sessions.filter(item => value === 'all' || !showFilters
      || (value === 'upcoming' && item.status === 'Scheduled' && Date.parse(item.endsAt) > now)
      || (value === 'past' && item.status !== 'Cancelled' && Date.parse(item.endsAt) <= now)
      || (value === 'cancelled' && item.status === 'Cancelled'))
  }

  const filteredSessions = sessionsForFilter(filter)
  const filteredIds = new Set(filteredSessions.map(item => item.id))
  const nearestWeek = recommendedWeekStart(filteredSessions, now)
  const currentWeek = weekStartFor(now)
  const days = weekDays(visibleWeek, filteredSessions, now)
  const visibleCount = days.reduce((total, day) => total + day.sessions.length, 0)
  const sortedSessions = [...sessions].sort((first, second) => Date.parse(first.startsAt) - Date.parse(second.startsAt))
  const nextSession = sortedSessions.find(session => session.status === 'Scheduled' && Date.parse(session.endsAt) > now)
  const cancelledCount = sessions.filter(session => session.status === 'Cancelled').length

  function canRecord(session) {
    return classStatus === 'Active' && session.status === 'Scheduled' && Date.parse(session.endsAt) + 30 * 60_000 > now
  }

  function displayState(session) {
    if (session.status === 'Scheduled') {
      if (Date.parse(session.endsAt) <= now) return { label: 'Đã qua giờ học', color: 'default' }
      if (Date.parse(session.startsAt) <= now) return { label: 'Đang diễn ra', color: 'success' }
      return { label: 'Sắp tới', color: 'processing' }
    }
    return sessionStatus[session.status] || { label: session.status || 'Chưa xác định', color: 'default' }
  }

  function renderActions(session, compact = false) {
    const canChange = session.status === 'Scheduled' && Date.parse(session.startsAt) > now
    const menuItems = [
      ...(canChange && onEditSession ? [{ key: 'edit', label: 'Đổi ngày / giờ học', icon: <EditOutlined />, onClick: () => onEditSession(session) }] : []),
      ...(canChange && onCancelSession ? [{ key: 'cancel', label: 'Hủy buổi học', danger: true, icon: <StopOutlined />, onClick: () => onCancelSession(session) }] : []),
    ]
    const showAttendance = onViewAttendance && session.coachUserId === attendanceCoachUserId && session.status !== 'Cancelled'
    if (!showAttendance && !menuItems.length) return null
    return <div className="swim-class-session-actions">
      {showAttendance && <Button type={canRecord(session) ? 'primary' : 'default'} size={compact ? 'small' : 'middle'}
        icon={<CheckSquareOutlined aria-hidden="true" />} onClick={() => onViewAttendance(session)}>
        {canRecord(session) ? 'Điểm danh' : 'Xem điểm danh'}
      </Button>}
      {menuItems.length > 0 && <Dropdown trigger={['click']} menu={{ items: menuItems }}>
        <Button size={compact ? 'small' : 'middle'} icon={<MoreOutlined aria-hidden="true" />}>Sửa / hủy buổi</Button>
      </Dropdown>}
    </div>
  }

  return <section id="class-schedule" className="swim-class-detail-panel" aria-label="Thời khóa biểu lớp học">
    <div className="swim-class-schedule-heading">
      <div><h2>{isCoachView ? 'Lịch học & điểm danh' : 'Lịch học'}</h2>
        {isCoachView && <p>Chọn buổi để xem hoặc ghi nhận điểm danh. Đổi lịch và hủy buổi trong “Sửa / hủy buổi”.</p>}
        {!isCoachView && showFilters && <p>Ưu tiên buổi sắp tới. Chọn bộ lọc để xem lại các buổi đã qua hoặc đã hủy.</p>}
      </div>
      {actions}
    </div>
    {sessions.length === 0 ? <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="Lớp chưa có buổi học." /> : <>
      {nextSession && (!showFilters || ['all', 'upcoming'].includes(filter)) && <div className="swim-class-next-session">
        <div><span>{Date.parse(nextSession.startsAt) <= now ? 'BUỔI ĐANG DIỄN RA' : isCoachView ? 'BUỔI HỌC SẮP TỚI' : 'BUỔI SẮP TỚI CỦA LỚP'}</span>
          <strong>{formatVietnamTime(nextSession.startsAt)} – {formatVietnamTime(nextSession.endsAt).slice(-5)}</strong>
          <p>Huấn luyện viên: {nextSession.coachName || 'Chưa cập nhật'}</p>
        </div>
        {onViewAttendance && nextSession.coachUserId === attendanceCoachUserId && <Button type={canRecord(nextSession) ? 'primary' : 'default'} icon={<CheckSquareOutlined aria-hidden="true" />} onClick={() => onViewAttendance(nextSession)}>{canRecord(nextSession) ? 'Điểm danh buổi này' : 'Xem học viên buổi này'}</Button>}
      </div>}
      {cancelledCount > 0 && <p className="swim-class-detail-timezone">{showFilters
        ? `Có ${cancelledCount} buổi đã hủy. Chọn mục “Đã hủy” để xem lý do.`
        : `Có ${cancelledCount} buổi đã hủy trong lịch bên dưới. Bạn không cần tham gia các buổi này.`}</p>}
      <div className="swim-class-schedule-toolbar">
        {showFilters && <Select aria-label="Lọc buổi học" value={filter} options={[
          { value: 'upcoming', label: 'Sắp tới & đang học' },
          { value: 'past', label: 'Đã qua giờ học' },
          { value: 'cancelled', label: 'Đã hủy' },
          { value: 'all', label: `Tất cả (${sessions.length} buổi)` },
        ]} onChange={value => { setFilter(value); setVisibleWeek(recommendedWeekStart(sessionsForFilter(value), now)) }} />}
        <div className="swim-class-schedule-view-switch" role="group" aria-label="Kiểu hiển thị lịch học">
        <Button type={view === 'list' ? 'primary' : 'default'} aria-pressed={view === 'list'} icon={<UnorderedListOutlined aria-hidden="true" />} onClick={() => setView('list')}>Danh sách</Button>
        <Button type={view === 'week' ? 'primary' : 'default'} aria-pressed={view === 'week'} icon={<CalendarOutlined aria-hidden="true" />} onClick={() => setView('week')}>Theo tuần</Button>
        </div>
      </div>
      {filteredSessions.length === 0 && <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="Không có buổi học trong mục này.">
        <Button onClick={() => { setFilter('all'); setVisibleWeek(recommendedWeekStart(sessions, now)) }}>Xem tất cả buổi học</Button>
      </Empty>}
      {view === 'list' && <div className="swim-class-session-list">
        {sortedSessions.map((session, index) => {
          if (!filteredIds.has(session.id)) return null
          const state = displayState(session)
          return <article className={`swim-class-session-list-row${session.id === nextSession?.id ? ' is-next' : ''}`} key={session.id}>
            <span className="swim-class-session-list-number">{index + 1}</span>
            <div className="swim-class-session-list-content"><strong>{formatVietnamTime(session.startsAt)} – {formatVietnamTime(session.endsAt).slice(-5)}</strong>
              <span><UserOutlined aria-hidden="true" /> Huấn luyện viên: {session.coachName || 'Chưa cập nhật'}</span>
              {session.status === 'Cancelled' && session.cancelReason && <span>Lý do hủy: {session.cancelReason}</span>}
            </div>
            <Tag color={state.color}>{state.label}</Tag>
            {renderActions(session)}
          </article>
        })}
      </div>}
      {view === 'week' && filteredSessions.length > 0 && <>
      <div className="swim-class-timetable-toolbar">
        <div className="swim-class-timetable-nav">
          <Button icon={<LeftOutlined />} aria-label="Tuần trước" onClick={() => setVisibleWeek(week => shiftWeek(week, -1))} />
          <strong aria-live="polite">{weekRangeLabel(visibleWeek)}</strong>
          <Button icon={<RightOutlined />} aria-label="Tuần sau" onClick={() => setVisibleWeek(week => shiftWeek(week, 1))} />
        </div>
        <div className="swim-class-timetable-shortcuts">
          <Button onClick={() => setVisibleWeek(currentWeek)} disabled={visibleWeek === currentWeek}>Tuần hiện tại</Button>
          <Button onClick={() => setVisibleWeek(nearestWeek)} disabled={visibleWeek === nearestWeek}>Buổi gần nhất</Button>
        </div>
      </div>
      <div className="swim-class-timetable-scroll" role="region" aria-label={`Thời khóa biểu tuần ${weekRangeLabel(visibleWeek)}`} tabIndex={0}>
        <div className="swim-class-timetable-grid">
          {days.map(day => <section key={day.dateKey} className={`swim-class-timetable-day${day.isToday ? ' is-today' : ''}`} aria-label={`${day.label}, ${day.dateLabel}`}>
            <header className="swim-class-timetable-day-header"><span>{day.label}</span><strong>{day.dateLabel}</strong></header>
            <div className="swim-class-timetable-day-body">
              {day.sessions.length === 0 ? <span className="swim-class-timetable-empty-day">Không có buổi</span>
                : day.sessions.map(session => {
                  const state = displayState(session)
                  return <article key={session.id} className={`swim-class-timetable-event${session.status === 'Cancelled' ? ' is-cancelled' : ''}`}>
                    <strong className="swim-class-timetable-time">{sessionTimeRange(session)}</strong>
                    <span className="swim-class-timetable-coach"><UserOutlined aria-hidden="true" /> {session.coachName || 'Chưa cập nhật'}</span>
                    <Tag color={state.color}>{state.label}</Tag>
                    {renderActions(session, true)}
                    {session.status === 'Cancelled' && session.cancelReason && <p className="swim-class-timetable-cancel-reason">Lý do hủy: {session.cancelReason}</p>}
                  </article>
                })}
            </div>
          </section>)}
        </div>
      </div>
      {visibleCount === 0 && <p className="swim-class-timetable-no-week">Tuần này chưa có buổi học. Chọn tuần khác để xem lịch.</p>}
      <p className="swim-class-detail-timezone">Trên màn hình nhỏ, vuốt ngang để xem đủ bảy ngày.</p>
      </>}
      <p className="swim-class-detail-timezone">Giờ học hiển thị theo giờ Việt Nam (UTC+7).</p>
    </>}
  </section>
}
