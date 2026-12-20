import { Alert, List, Typography } from "antd";
import dayjs from "dayjs";

export default function TaskChanges({ changes }) {
  const tasks = changes?.tasks || [];
  const warnings = changes?.warnings || [];
  if (!tasks.length && !warnings.length) return null;
  return (
    <div aria-label="Thay đổi công việc và cảnh báo">
      {tasks.length > 0 && <List size="small" header="Công việc bị ảnh hưởng" dataSource={tasks} renderItem={(task) => {
        const assignment = task.assignedEmployeeId
          ? `Đã giao cho ${task.assignedEmployeeName || "Chưa có thông tin"}`
          : "Chưa phân công";
        const previous =
          task.previousEmployeeName &&
          task.previousEmployeeId &&
          task.previousEmployeeId !== task.assignedEmployeeId
            ? ` (trước đó: ${task.previousEmployeeName})`
            : "";
        return <List.Item key={task.taskId}><Typography.Text>{task.taskName || "Công việc ca trực"}: {assignment}{previous}</Typography.Text></List.Item>;
      }} />}
      {warnings.map((warning) => <Alert key={`${warning.date}-${warning.shiftId}`} type="warning" showIcon
        message={`${dayjs(warning.date).format("DD/MM/YYYY")} · ${warning.shiftName || "Ca làm"}`}
        description={`Sales/Admin: ${warning.salesOrAdminCount}/1 · Cứu hộ: ${warning.lifeguardCount}/2 · Chưa phân công: ${(warning.unassignedTaskIds || []).length}`} />)}
    </div>
  );
}
