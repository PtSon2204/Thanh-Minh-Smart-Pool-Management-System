const vietnamDateTime = new Intl.DateTimeFormat("sv-SE", {
  timeZone: "Asia/Ho_Chi_Minh", year: "numeric", month: "2-digit", day: "2-digit",
  hour: "2-digit", minute: "2-digit", hourCycle: "h23",
});

export function formatVietnamLocalDateTime(value) {
  if (!value) return "";
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return "";
  const parts = Object.fromEntries(vietnamDateTime.formatToParts(date).map(({ type, value: part }) => [type, part]));
  return `${parts.year}-${parts.month}-${parts.day}T${parts.hour}:${parts.minute}`;
}

function validDate(date) {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(date || "")) return false;
  const parsed = new Date(`${date}T00:00:00Z`);
  return !Number.isNaN(parsed.getTime()) && parsed.toISOString().slice(0, 10) === date;
}

function minuteOfDay(value) {
  if (!/^\d{2}:\d{2}$/.test(value || "")) return -1;
  const [hour, minute] = value.split(":").map(Number);
  return hour < 24 && minute < 60 ? hour * 60 + minute : -1;
}

export function earliestCorrectionCheckIn(startTime) {
  const start = minuteOfDay(startTime?.slice(0, 5));
  if (start < 0) return null;
  const earliest = Math.max(0, start - 60);
  return `${String(Math.floor(earliest / 60)).padStart(2, "0")}:${String(earliest % 60).padStart(2, "0")}`;
}

export function correctionTimeAllowed(time, workDate, startTime, field, now = new Date()) {
  const minute = minuteOfDay(time);
  const earliest = earliestCorrectionCheckIn(startTime);
  if (minute < 0 || !earliest || !["checkIn", "checkOut"].includes(field)) return false;
  if (field === "checkIn" && minute < minuteOfDay(earliest)) return false;
  const serialized = serializeVietnamDateAndTime(workDate, time);
  return serialized !== null && Date.parse(serialized) <= now.getTime();
}

function serializeVietnamDateAndTime(date, time) {
  if (!validDate(date) || minuteOfDay(time) < 0) return null;
  return `${date}T${time}:00+07:00`;
}

export function serializeCorrectionTime(time, workDate, startTime, field, now = new Date()) {
  if (!correctionTimeAllowed(time, workDate, startTime, field, now)) return null;
  return serializeVietnamDateAndTime(workDate, time);
}

export function formatVietnamTime(value) {
  const formatted = formatVietnamLocalDateTime(value);
  return formatted ? formatted.slice(11) : "";
}

export function isAfterVietnamLocalDateTime(later, earlier) {
  return Boolean(later && earlier && minuteOfDay(later.slice(11)) >= 0 && minuteOfDay(earlier.slice(11)) >= 0 && Date.parse(`${later}:00+07:00`) > Date.parse(`${earlier}:00+07:00`));
}
