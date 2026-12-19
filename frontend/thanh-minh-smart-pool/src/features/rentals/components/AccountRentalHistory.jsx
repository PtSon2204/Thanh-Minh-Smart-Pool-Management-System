import { useState } from "react";
import { Alert, Button, DatePicker, Empty, Pagination, Select, Spin, Table, Tag } from "antd";
import { useQuery } from "@tanstack/react-query";
import rentalService from "../services/rentalService";
import userService from "../../users/services/userService";

const PAGE_SIZE = 10;
const FILTER_STATUSES = ["Renting", "Returned", "Completed", "Resolved", "Damaged", "Lost"];
const statusLabels = { Renting: "Đang thuê", Returned: "Đã trả", Completed: "Đã hoàn tất", Resolved: "Đã xử lý", Damaged: "Hư hỏng", Lost: "Thất lạc" };
const statusColors = { Renting: "processing", Returned: "success", Completed: "success", Resolved: "success", Damaged: "warning", Lost: "error" };
const currency = new Intl.NumberFormat("vi-VN", { style: "currency", currency: "VND" });
const dateTime = new Intl.DateTimeFormat("vi-VN", { dateStyle: "short", timeStyle: "short" });
const showDate = (value) => value ? dateTime.format(new Date(value)) : "—";
const showMoney = (value) => value == null ? "—" : currency.format(value);

export default function AccountRentalHistory({ accountId, audience, active = true }) {
  const [status, setStatus] = useState();
  const [date, setDate] = useState();
  const [pageIndex, setPageIndex] = useState(1);
  const params = { status, date: date?.format("YYYY-MM-DD"), pageIndex, pageSize: PAGE_SIZE };
  const isAdmin = audience === "admin";
  const history = useQuery({
    queryKey: ["account-rentals", audience, accountId, params],
    queryFn: ({ signal }) => isAdmin
      ? userService.getRentals(accountId, params, signal)
      : rentalService.getMyRentals(params, signal),
    enabled: Boolean(active && accountId && (isAdmin || audience === "customer")),
    retry: false,
  });
  const rows = history.data?.items || [];
  const columns = [
    { title: "Sản phẩm", dataIndex: "productName", key: "productName", render: (value, row) => <span title={row.orderCode}>{value || "—"}</span> },
    { title: "Thời gian thuê", dataIndex: "rentTime", key: "rentTime", render: showDate },
    { title: "Thời gian trả", dataIndex: "returnTime", key: "returnTime", render: showDate },
    { title: "Số lượng", key: "quantity", render: (_, row) => <span>{row.outstandingQuantity} còn · {row.returnedQuantity} trả · {row.damagedQuantity} hỏng · {row.lostQuantity} mất <small>(tổng {row.quantity})</small></span> },
    { title: "Trạng thái thuê", dataIndex: "status", key: "status", render: (value) => <Tag color={statusColors[value]}>{statusLabels[value] || "Chưa xác định"}</Tag> },
    { title: "Trạng thái đơn", dataIndex: "orderStatus", key: "orderStatus", render: (value) => <Tag>{statusLabels[value] || "Chưa xác định"}</Tag> },
    { title: "Phí thuê", dataIndex: "rentalFeeTotal", key: "rentalFeeTotal", render: showMoney },
    { title: "Tiền cọc", dataIndex: "depositAmount", key: "depositAmount", render: showMoney },
  ];

  return <section aria-label="Lịch sử thuê đồ" style={{ marginTop: 20 }}>
    <h3 style={{ marginBottom: 12 }}>Lịch sử thuê đồ</h3>
    <div style={{ display: "flex", gap: 8, flexWrap: "wrap", marginBottom: 12 }}>
      <Select aria-label="Lọc trạng thái thuê" allowClear placeholder="Tất cả trạng thái" style={{ width: 190 }} value={status} options={FILTER_STATUSES.map((value) => ({ value, label: statusLabels[value] }))} onChange={(value) => { setStatus(value); setPageIndex(1); }} />
      <DatePicker aria-label="Lọc ngày thuê" placeholder="Ngày thuê" format="DD/MM/YYYY" value={date} onChange={(value) => { setDate(value); setPageIndex(1); }} />
    </div>
    {history.isPending && <div style={{ padding: 24, textAlign: "center" }}><Spin /></div>}
    {history.isError && <Alert type="error" showIcon message="Không thể tải lịch sử thuê đồ" description={history.error?.response?.data?.message || "Vui lòng thử lại."} action={<Button size="small" onClick={() => history.refetch()}>Thử lại</Button>} />}
    {!history.isPending && !history.isError && rows.length === 0 && <Empty description="Chưa có lịch sử thuê đồ." />}
    {!history.isPending && !history.isError && rows.length > 0 && <>
      <Table size="small" rowKey={(row) => `${row.orderId}-${row.productId}`} columns={columns} dataSource={rows} pagination={false} scroll={{ x: 1050 }} />
      <Pagination size="small" style={{ marginTop: 12, textAlign: "right" }} current={pageIndex} pageSize={PAGE_SIZE} total={history.data?.totalCount || 0} showSizeChanger={false} onChange={setPageIndex} />
    </>}
  </section>;
}
