import { vietnamToday } from "./scheduleUtils.js";

export function manualAttendanceAction(assignment, today = vietnamToday()) {
  if (assignment.workDate !== today) return null;
  if (
    assignment.status === "Scheduled" &&
    !assignment.checkInTime &&
    !assignment.checkOutTime
  )
    return "check-in";
  if (
    assignment.status === "Present" &&
    assignment.checkInTime &&
    !assignment.checkOutTime
  )
    return "check-out";
  return null;
}

export function canReplaceAssignment(assignment, now = Date.now()) {
  if (
    assignment.status !== "Scheduled" ||
    assignment.checkInTime ||
    assignment.checkOutTime ||
    !assignment.workDate ||
    !assignment.startTime
  )
    return false;
  // A Vietnam shift start is an absolute instant, independent of browser timezone.
  const start = Date.parse(`${assignment.workDate}T${assignment.startTime}+07:00`);
  return now < start;
}
