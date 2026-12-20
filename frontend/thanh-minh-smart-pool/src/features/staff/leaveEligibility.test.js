import test from "node:test";
import assert from "node:assert/strict";
import { canRequestLeave } from "./leaveEligibility.js";

test("leave requires a scheduled shift strictly before its Vietnam start time", () => {
  const shift = { status: "Scheduled", workDate: "2026-12-20", startTime: "13:30:00" };
  assert.equal(canRequestLeave(shift, Date.parse("2026-12-20T06:29:59Z")), true);
  assert.equal(canRequestLeave(shift, Date.parse("2026-12-20T06:30:00Z")), false);
  assert.equal(canRequestLeave(shift, Date.parse("2026-12-21T00:00:00Z")), false);
  assert.equal(canRequestLeave({ ...shift, status: "Cancelled" }, 0), false);
  assert.equal(canRequestLeave({ ...shift, checkInTime: "2026-12-20T06:20:00Z" }, 0), false);
  assert.equal(canRequestLeave({ ...shift, startTime: null }, 0), false);
});
