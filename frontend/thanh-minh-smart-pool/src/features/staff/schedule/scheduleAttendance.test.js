import assert from "node:assert/strict";
import test from "node:test";
import {
  formatVietnamClock,
  toScheduleAttendanceRows,
} from "./scheduleAttendance.js";

const base = {
  id: "assignment-1",
  workDate: "2026-12-10",
  shiftName: "Ca sáng",
  startTime: "09:00:00",
  endTime: "17:00:00",
};

test("scheduled assignment with no attendance shows dashes and a Vietnamese status", () => {
  const [row] = toScheduleAttendanceRows([
    { ...base, checkInTime: null, checkOutTime: null, status: "Scheduled" },
  ]);
  assert.equal(row.workDateLabel, "10/12/2026");
  assert.equal(row.startLabel, "09:00");
  assert.equal(row.endLabel, "17:00");
  assert.equal(row.checkInLabel, "-");
  assert.equal(row.checkOutLabel, "-");
  assert.equal(row.statusText, "Đã lên lịch");
});

test("check-in only shows the check-in time and a dash for checkout", () => {
  const [row] = toScheduleAttendanceRows([
    {
      ...base,
      checkInTime: "2026-12-10T02:05:00Z",
      checkOutTime: null,
      status: "Present",
    },
  ]);
  assert.equal(row.checkInLabel, "09:05");
  assert.equal(row.checkOutLabel, "-");
  assert.equal(row.statusText, "Có mặt");
});

test("completed attendance shows both times and Hoàn thành", () => {
  const [row] = toScheduleAttendanceRows([
    {
      ...base,
      checkInTime: "2026-12-10T02:05:00Z",
      checkOutTime: "2026-12-10T10:15:00Z",
      status: "Completed",
    },
  ]);
  assert.equal(row.checkInLabel, "09:05");
  assert.equal(row.checkOutLabel, "17:15");
  assert.equal(row.statusText, "Hoàn thành");
  assert.equal(row.statusTone, "blue");
});

test("corrected attendance timestamps are reflected", () => {
  const [row] = toScheduleAttendanceRows([
    {
      ...base,
      checkInTime: "2026-12-10T00:30:00Z",
      checkOutTime: "2026-12-10T09:00:00Z",
      status: "Completed",
    },
  ]);
  assert.equal(row.checkInLabel, "07:30");
  assert.equal(row.checkOutLabel, "16:00");
});

test("one row per assignment and the assignment work date is preserved", () => {
  const rows = toScheduleAttendanceRows([
    { ...base, id: "a", checkInTime: null, checkOutTime: null, status: "Scheduled" },
    { ...base, id: "b", workDate: "2026-12-11", checkInTime: null, checkOutTime: null, status: "Scheduled" },
  ]);
  assert.equal(rows.length, 2);
  assert.deepEqual(rows.map((row) => row.id), ["a", "b"]);
  assert.equal(rows[1].workDateLabel, "11/12/2026");
});

test("unknown status is not shown as a raw English value", () => {
  const [row] = toScheduleAttendanceRows([
    { ...base, checkInTime: null, checkOutTime: null, status: "WeirdEnum" },
  ]);
  assert.equal(row.statusText, "Chưa xác định");
});

test("Vietnam clock formatter uses HH:mm and tolerates overnight instants", () => {
  assert.equal(formatVietnamClock(null), "-");
  assert.equal(formatVietnamClock(undefined), "-");
  assert.equal(formatVietnamClock("2026-12-10T02:05:00Z"), "09:05");
  assert.equal(formatVietnamClock("2026-12-10T17:30:00Z"), "00:30");
  assert.match(formatVietnamClock("2026-12-10T02:05:00Z"), /^\d{2}:\d{2}$/);
});
