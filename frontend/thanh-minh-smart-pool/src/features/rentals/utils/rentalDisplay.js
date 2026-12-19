const UNKNOWN = "Chưa xác định";

export function rentalTransactionKindLabel(kind) {
  return (
    { Collection: "Thanh toán", Settlement: "Quyết toán", Refund: "Hoàn tiền" }[
      kind
    ] || UNKNOWN
  );
}

export function rentalPaymentStatusLabel(status) {
  return (
    {
      PENDING: "Chờ thanh toán",
      PARTIAL: "Đã thu một phần",
      PAID: "Đã thu đủ",
      ISSUED: "Đã xuất đồ",
      EXPIRED: "Đã hết hạn",
      CANCELLED: "Đã hủy",
      FAILED: "Thất bại",
    }[status] || UNKNOWN
  );
}

export function rentalOrderStatusLabel(status) {
  return (
    {
      Renting: "Đang thuê",
      Completed: "Đã hoàn tất",
      Returned: "Trả bình thường",
      Resolved: "Đã xử lý",
    }[status] || UNKNOWN
  );
}

export function rentalTransactionMethodLabel(method) {
  if (method === "CASH") return "Tiền mặt tại quầy";
  if (method === "TRANSFER") return "Chuyển khoản";
  if (method === "MANUAL") return "Thủ công/lịch sử, không xác minh tiền mặt";
  return "Chưa có dữ liệu";
}
