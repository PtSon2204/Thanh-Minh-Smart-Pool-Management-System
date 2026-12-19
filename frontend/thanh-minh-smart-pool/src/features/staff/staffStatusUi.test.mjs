import test from "node:test";
import assert from "node:assert/strict";
import {
  employmentStatusLabel,
  leaveStatusLabel,
  scheduleDetailCodeLabel,
  scheduleResultStatusLabel,
  taskStatusLabel,
} from "./staffStatusUi.js";

test("schedule result and detail codes use Vietnamese labels", () => {
  assert.equal(scheduleResultStatusLabel("completed"), "Hoàn thành");
  assert.equal(scheduleResultStatusLabel("conflict"), "Xung đột lịch");
  assert.equal(
    scheduleResultStatusLabel("skipped_ineligible"),
    "Bỏ qua do nhân viên không đủ điều kiện",
  );
  assert.equal(
    scheduleDetailCodeLabel("employee_ineligible"),
    "Nhân viên không đủ điều kiện",
  );
  assert.equal(scheduleDetailCodeLabel("unexpected_code"), "Chưa xác định");
});

test("leave, task, and employment statuses never expose raw enum values", () => {
  assert.equal(leaveStatusLabel("Pending"), "Chờ xử lý");
  assert.equal(leaveStatusLabel("Approved"), "Đã duyệt");
  assert.equal(leaveStatusLabel("Rejected"), "Đã từ chối");
  assert.equal(leaveStatusLabel("Unknown"), "Chưa xác định");
  assert.equal(taskStatusLabel("Unassigned"), "Chưa phân công");
  assert.equal(taskStatusLabel("InProgress"), "Đang thực hiện");
  assert.equal(employmentStatusLabel("Inactive"), "Không hoạt động");
  assert.equal(employmentStatusLabel("Weird"), "Chưa xác định");
});
