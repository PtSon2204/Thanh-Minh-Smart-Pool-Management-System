import { useEffect, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Alert, Button, DatePicker, Form, Input, Popconfirm, Select, Space, Table, Tag, Typography } from "antd";
import dayjs from "dayjs";
import staffService from "../services/staffService";
import { invalidateStaffScheduling } from "../hooks/useStaffs";
import TaskChanges from "./TaskChanges";
import { canRequestLeave } from "../leaveEligibility.js";
import {
  leaveStatusColor,
  leaveStatusLabel,
} from "../staffStatusUi";

const statusValues = ["Pending", "Approved", "Rejected"];
const errorText = (error) => error?.response?.data?.message || error?.response?.data?.detail || "Không thể thực hiện. Vui lòng thử lại.";

function shiftScopeText(row, assignments) {
  const fromRequest = (row.shifts || []).map((shift) =>
    shift.shiftName
      ? `${shift.shiftName}${shift.startTime && shift.endTime ? ` (${shift.startTime.slice(0, 5)}–${shift.endTime.slice(0, 5)})` : ""}`
      : "Chưa có thông tin ca",
  );
  if (fromRequest.length) return fromRequest.join(", ");
  return (row.employeeShiftIds || []).map((id) => {
    const shift = assignments.find((item) => item.id === id);
    return shift
      ? `${shift.shiftName} (${shift.startTime?.slice(0, 5)}–${shift.endTime?.slice(0, 5)})`
      : "Chưa có thông tin ca";
  }).join(", ");
}

export default function LeaveRequests({ admin, assignments = [], employees = [], sessionUserId }) {
  const client = useQueryClient();
  const [form] = Form.useForm();
  const scope = Form.useWatch("scope", form) || "Shift";
  const [pageIndex, setPageIndex] = useState(1);
  const [status, setStatus] = useState();
  const [date, setDate] = useState();
  const [dateRange, setDateRange] = useState();
  const [employeeId, setEmployeeId] = useState();
  const [result, setResult] = useState(null);
  const [submitUncertain, setSubmitUncertain] = useState(false);
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    if (admin) return;
    const timer = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(timer);
  }, [admin]);
  const params = { pageIndex, pageSize: 10, ...(admin && status ? { status } : {}), ...(admin && date ? { date } : {}), ...(admin && dateRange?.[0] ? { fromDate: dateRange[0].format("YYYY-MM-DD") } : {}), ...(admin && dateRange?.[1] ? { toDate: dateRange[1].format("YYYY-MM-DD") } : {}), ...(admin && employeeId ? { employeeId } : {}) };
  const requests = useQuery({ queryKey: ["staff-leave-requests", admin ? "admin" : "me", sessionUserId, params],
    queryFn: ({ signal }) => staffService.getLeaveRequests(params, signal, !admin), enabled: Boolean(sessionUserId) });
  const submit = useMutation({ mutationFn: staffService.submitLeaveRequest, retry: false, onError: (error) => { if (!error.response) setSubmitUncertain(true); }, onSuccess: async () => {
    form.resetFields(); setPageIndex(1); await invalidateStaffScheduling(client);
  } });
  const decide = useMutation({ mutationFn: staffService.decideLeaveRequest, retry: false, onSuccess: async (data) => {
    setResult(data); await invalidateStaffScheduling(client);
  } });
  const owned = assignments.filter((item) => !item.localId && item.employeeId === sessionUserId);
  const scheduled = owned.filter((item) => canRequestLeave(item, now));
  const dates = [...new Set(scheduled.map((item) => item.workDate))].filter((date) =>
    owned.filter((item) => item.workDate === date && item.status === "Scheduled")
      .every((item) => canRequestLeave(item, now)),
  ).sort();
  const submitRequest = (values) => {
    const eligible = values.scope === "Shift"
      ? scheduled.some((item) => item.id === values.shift && canRequestLeave(item))
      : dates.includes(values.date) && owned.filter((item) => item.workDate === values.date && item.status === "Scheduled").every((item) => canRequestLeave(item));
    if (!eligible) {
      form.setFields([{ name: values.scope === "Shift" ? "shift" : "date", errors: ["Chỉ có thể xin nghỉ ca chưa bắt đầu. Hãy chọn lại."] }]);
      return;
    }
    submit.mutate({ scope: values.scope, reason: values.reason.trim(), ...(values.scope === "Shift" ? { employeeShiftId: values.shift } : { date: values.date }) });
  };
  const columns = [
    ...(admin ? [{ title: "Nhân viên", key: "employee", render: (_, row) => row.employeeName || "Chưa có thông tin" }] : []),
    { title: "Ngày", dataIndex: "requestedDate", render: (value) => dayjs(value).format("DD/MM/YYYY") },
    { title: "Phạm vi", key: "scope", render: (_, row) => <>{row.scope === "Day" ? "Cả ngày" : "Một ca"}<br /><Typography.Text type="secondary">{shiftScopeText(row, assignments)}</Typography.Text></> },
    { title: "Lý do", dataIndex: "reason" },
    { title: "Trạng thái", dataIndex: "status", render: (value) => <Tag color={leaveStatusColor(value)}>{leaveStatusLabel(value)}</Tag> },
    ...(admin ? [{ title: "Quyết định", key: "actions", render: (_, row) => row.status === "Pending" ? <Space wrap>
      <Popconfirm title="Duyệt yêu cầu này?" description="Ca liên quan sẽ được xử lý theo lịch hiện tại." onConfirm={() => decide.mutate({ id: row.id, decision: "Approve" })}><Button size="small" type="primary" disabled={decide.isPending}>Duyệt</Button></Popconfirm>
      <Popconfirm title="Từ chối yêu cầu này?" onConfirm={() => decide.mutate({ id: row.id, decision: "Reject" })}><Button size="small" disabled={decide.isPending}>Từ chối</Button></Popconfirm>
    </Space> : row.decisionAtUtc ? dayjs(row.decisionAtUtc).format("DD/MM/YYYY HH:mm") : "—" }] : []),
  ];
  return <section className="service-list-table" aria-label={admin ? "Quản lý đơn xin nghỉ" : "Đơn xin nghỉ của tôi"}>
    <Typography.Title level={4}>Đơn xin nghỉ</Typography.Title>
    {!admin && <>
      <Typography.Paragraph type="secondary">Đơn chờ duyệt không thay đổi lịch làm việc. Chọn ca hoặc ngày đang hiển thị trong tuần.</Typography.Paragraph>
      <Form form={form} layout="vertical" initialValues={{ scope: "Shift" }} onFinish={submitRequest}>
        <Space wrap align="start">
          <Form.Item name="scope" label="Phạm vi"><Select style={{ width: 130 }} options={[{ value: "Shift", label: "Một ca" }, { value: "Day", label: "Cả ngày" }]} /></Form.Item>
          {scope === "Shift" ? <Form.Item name="shift" label="Ca làm" rules={[{ required: true, message: "Chọn ca làm." }]}><Select showSearch optionFilterProp="label" style={{ width: 270 }} placeholder="Chọn ca" options={scheduled.map((item) => ({ value: item.id, label: `${dayjs(item.workDate).format("DD/MM/YYYY")} · ${item.shiftName} (${item.startTime?.slice(0, 5)}–${item.endTime?.slice(0, 5)})` }))} /></Form.Item> :
            <Form.Item name="date" label="Ngày làm" rules={[{ required: true, message: "Chọn ngày làm." }]}><Select style={{ width: 160 }} placeholder="Chọn ngày" options={dates.map((value) => ({ value, label: dayjs(value).format("DD/MM/YYYY") }))} /></Form.Item>}
        </Space>
        <Form.Item name="reason" label="Lý do" rules={[{ required: true, whitespace: true, message: "Nhập lý do." }, { max: 2000 }]}><Input.TextArea maxLength={2000} showCount rows={2} /></Form.Item>
        <Button htmlType="submit" type="primary" loading={submit.isPending} disabled={submitUncertain}>Gửi yêu cầu</Button>
        {submit.isSuccess && <Typography.Text type="success"> Đã gửi yêu cầu chờ duyệt.</Typography.Text>}
        {submit.isError && <Alert type="error" showIcon message={errorText(submit.error)} />}
        {submitUncertain && <Alert type="warning" showIcon message="Chưa xác định kết quả gửi đơn." description="Kiểm tra danh sách yêu cầu trước khi gửi lại." action={<Button onClick={async () => { const refreshed = await requests.refetch(); if (!refreshed.isError) setSubmitUncertain(false); }}>Kiểm tra danh sách</Button>} />}
      </Form>
    </>}
    {admin && <Space wrap style={{ marginBottom: 12 }}>
      <Select allowClear placeholder="Tất cả trạng thái" aria-label="Lọc trạng thái yêu cầu" style={{ width: 170 }} value={status} onChange={(value) => { setStatus(value); setPageIndex(1); }} options={statusValues.map((value) => ({ value, label: leaveStatusLabel(value) }))} />
      <DatePicker placeholder="Ngày yêu cầu" value={date ? dayjs(date) : null} onChange={(value) => { setDate(value?.format("YYYY-MM-DD")); setPageIndex(1); }} />
      <DatePicker.RangePicker value={dateRange} onChange={(value) => { setDateRange(value); setPageIndex(1); }} placeholder={["Từ ngày", "Đến ngày"]} />
      <Select allowClear showSearch optionFilterProp="label" placeholder="Nhân viên" style={{ width: 220 }} value={employeeId} onChange={(value) => { setEmployeeId(value); setPageIndex(1); }} options={employees.map((item) => ({ value: item.employeeId, label: item.name }))} />
    </Space>}
    {decide.isError && <Alert type="error" showIcon message={errorText(decide.error)} />}
    {result && <><Alert type="success" showIcon message={`Yêu cầu: ${leaveStatusLabel(result.status)}`} /><TaskChanges changes={result.taskChanges} /></>}
    {requests.isError ? <Alert type="error" showIcon message="Không tải được đơn xin nghỉ." description={errorText(requests.error)} action={<Button onClick={() => requests.refetch()}>Thử lại</Button>} /> :
      <Table rowKey="id" size="small" loading={requests.isLoading} columns={columns} dataSource={requests.data?.items || []} scroll={{ x: "max-content" }} pagination={{ current: pageIndex, pageSize: 10, total: requests.data?.totalCount || 0, onChange: setPageIndex, showSizeChanger: false }} locale={{ emptyText: "Không có yêu cầu." }} />}
  </section>;
}
