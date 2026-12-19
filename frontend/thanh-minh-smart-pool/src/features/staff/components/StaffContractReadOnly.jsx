import { Alert, Button, Spin, Table, Typography } from "antd";
import { useQuery } from "@tanstack/react-query";
import { workPatternService } from "../services/workPatternService";
import { formatOnboardingDate, onboardingError } from "../staffUi";
import ContractTermsSummary from "./ContractTermsSummary";
import { DatedContractSchedule } from "./StaffContractSchedule";

export default function StaffContractReadOnly({ employeeId }) {
  const query = useQuery({
    queryKey: ["staff-work-pattern", employeeId],
    queryFn: () => workPatternService.get(employeeId),
    enabled: Boolean(employeeId),
    retry: false,
  });
  if (query.isError)
    return (
      <Alert
        type="error"
        showIcon
        title="Không thể tải hợp đồng và lịch tuần"
        description={onboardingError(query.error)}
        action={
          <Button size="small" onClick={() => query.refetch()}>
            Thử lại
          </Button>
        }
      />
    );
  if (query.isPending) return <Spin aria-label="Đang tải hợp đồng" />;
  const view = query.data;
  return (
    <div className="staff-contract-stack">
      <ContractTermsSummary
        contract={view.contract}
        shifts={view.shifts || []}
      />
      {view.contract && (
        <DatedContractSchedule
          key={`${employeeId}:${view.contract.startDate}:${view.contract.endDate}`}
          employeeId={employeeId}
          contract={view.contract}
        />
      )}
      <Typography.Title level={5}>Lịch sử phiên bản</Typography.Title>
      <Table
        rowKey="id"
        size="small"
        pagination={{ pageSize: 5 }}
        dataSource={view.history || []}
        scroll={{ x: 680 }}
        locale={{ emptyText: "Chưa có lịch sử phiên bản." }}
        columns={[
          { title: "Phiên bản", dataIndex: "version" },
          {
            title: "Áp dụng từ",
            dataIndex: "effectiveFrom",
            render: (value) => formatOnboardingDate(value),
          },
          {
            title: "Bắt đầu hợp đồng",
            render: (_, item) => formatOnboardingDate(item.contract.startDate),
          },
          {
            title: "Kết thúc hợp đồng",
            render: (_, item) => formatOnboardingDate(item.contract.endDate),
          },
        ]}
      />
    </div>
  );
}
