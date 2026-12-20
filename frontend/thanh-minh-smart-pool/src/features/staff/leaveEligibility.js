export function canRequestLeave(assignment, now = Date.now()) {
  const startsAt = Date.parse(`${assignment.workDate}T${assignment.startTime}+07:00`);
  return assignment.status === "Scheduled" && !assignment.checkInTime && startsAt > now;
}
