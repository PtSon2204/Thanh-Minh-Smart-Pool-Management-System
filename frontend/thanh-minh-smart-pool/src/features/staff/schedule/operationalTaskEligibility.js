// Checklist submission accepts the exact end instant. Other task types are unchanged.
export function isChecklistExpired(task, now = Date.now()) {
  if (task?.taskType !== "EquipmentChecklist" || !task.dueAtUtc) return false;
  const due = Date.parse(task.dueAtUtc);
  return Number.isFinite(due) && now > due;
}
