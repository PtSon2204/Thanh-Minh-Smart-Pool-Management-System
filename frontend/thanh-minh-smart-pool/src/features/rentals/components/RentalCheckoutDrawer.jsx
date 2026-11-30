import { DeleteOutlined, PlusOutlined } from "@ant-design/icons";
import {
  Alert,
  Button,
  Checkbox,
  Drawer,
  Form,
  Input,
  InputNumber,
  Pagination,
  Radio,
  Select,
} from "antd";
import { useEffect, useMemo, useRef, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import {
  applyRentalFieldErrors,
  getRentalErrorMessage,
  useRentalQuote,
} from "../hooks/useRentalMutations";
import {
  createRentalRequestId,
  isRentalRequestOutcomeUncertain,
} from "../utils/rentalRequests";
import { useServices } from "../../services/hooks/useServices";
import rentalService from "../services/rentalService";
import { buildRentalCheckout, freezeCheckoutPayload, itemsSignature, validRentalItems } from "../utils/checkoutPayload";
import "../styles/rentalCheckout.css";

const PRODUCT_PAGE_SIZE = 20;
const VIETNAMESE_MOBILE_PHONE_PATTERN = /^(?:0|\+84)[35789][0-9]{8}$/;

export default function RentalCheckoutDrawer({
  open,
  mutation,
  paymentState,
  onClose,
  onSuccess,
}) {
  const [form] = Form.useForm();
  const submitting = useRef(false);
  const quoteVersion = useRef(0);
  const [searchTerm, setSearchTerm] = useState("");
  const [pageIndex, setPageIndex] = useState(1);
  const [quote, setQuote] = useState(null);
  const [quoteSignature, setQuoteSignature] = useState(null);
  const [frozenCheckout, setFrozenCheckout] = useState(null);
  const [customerSearch, setCustomerSearch] = useState("");
  const [debouncedCustomerSearch, setDebouncedCustomerSearch] = useState("");
  const [customerPage, setCustomerPage] = useState(1);
  const [selectedCustomer, setSelectedCustomer] = useState(null);
  const [quoteError, setQuoteError] = useState(null);
  const [quoteLoading, setQuoteLoading] = useState(false);
  const [quoteRetry, setQuoteRetry] = useState(0);
  const quoteMutation = useRentalQuote();
  const resetQuoteMutation = quoteMutation.reset;
  const formItems = Form.useWatch("items", form) || [];
  const paymentMethod = Form.useWatch("paymentMethod", form);
  const hasPaymentMethod = Boolean(paymentMethod);
  const customerType = Form.useWatch("customerType", form);
  const customerName = Form.useWatch("customerName", form);
  const customerPhone = Form.useWatch("customerPhone", form);
  const collectionConfirmed = Form.useWatch("collectionConfirmed", form);
  const customerQuery = useQuery({
    queryKey: ["rental-customers", debouncedCustomerSearch, customerPage],
    queryFn: ({ signal }) => rentalService.searchCustomers({ searchTerm: debouncedCustomerSearch || undefined, pageIndex: customerPage, pageSize: 20 }, signal),
    enabled: open && customerType === "REGISTERED" && customerSearch === debouncedCustomerSearch,
    retry: false,
  });
  useEffect(() => {
    const timer = setTimeout(() => setDebouncedCustomerSearch(customerSearch), 300);
    return () => clearTimeout(timer);
  }, [customerSearch]);
  const productsQuery = useServices({
    isActive: true,
    searchTerm: searchTerm || undefined,
    pageIndex,
    pageSize: PRODUCT_PAGE_SIZE,
  });
  const { refetch: refetchProducts } = productsQuery;
  const productById = useMemo(
    () =>
      new Map(
        (productsQuery.data?.items || []).map((product) => [
          product.id,
          product,
        ]),
      ),
    [productsQuery.data?.items],
  );
  const currentSignature = itemsSignature(formItems);
  const quoteIsCurrent = Boolean(quote && quoteSignature === currentSignature);
  const isLocked = Boolean(frozenCheckout);
  const isPending = mutation.isPending || paymentState.creating;
  const validItems = validRentalItems(formItems) && formItems.every((item) => {
    const product = productById.get(item.productId);
    return !product || item.quantity <= product.stockQuantity;
  });
  const customerValid = (customerType === "WALK_IN" || customerType === "REGISTERED" && selectedCustomer?.id) &&
    Boolean(customerName?.trim()) && customerName.trim().length <= 255 &&
    VIETNAMESE_MOBILE_PHONE_PATTERN.test(customerPhone?.trim() || "");

  useEffect(() => {
    if (open) refetchProducts();
  }, [open, refetchProducts]);

  const options = (productsQuery.data?.items || []).map((product) => {
    const tracked = Number.isInteger(product.stockQuantity);
    const available = tracked && product.stockQuantity > 0;
    return {
      value: product.id,
      label: product.name,
      stockLabel: tracked ? `Tồn: ${product.stockQuantity}` : "Không theo dõi",
      disabled: !available,
    };
  });

  const handleSearch = (value) => {
    setSearchTerm(value);
    setPageIndex(1);
  };

  const clearQuote = () => {
    if (isLocked) return;
    resetQuoteMutation();
    mutation.reset();
    quoteVersion.current += 1;
    setQuote(null);
    setQuoteSignature(null);
    setQuoteError(null);
    setQuoteLoading(false);
    form.setFieldValue("collectionConfirmed", false);
  };

  const quoteRequest = quoteMutation.mutateAsync;
  useEffect(() => {
    if (!open || !hasPaymentMethod || !validItems || isLocked || paymentState.hasUncertainOutcome || quoteIsCurrent) return undefined;
    const requestVersion = ++quoteVersion.current;
    const items = JSON.parse(currentSignature);
    const timer = setTimeout(async () => {
      setQuoteLoading(true);
      setQuoteError(null);
      try {
        const result = await quoteRequest({ items });
        if (quoteVersion.current !== requestVersion) return;
        setQuote(result);
        setQuoteSignature(currentSignature);
      } catch (error) {
        if (quoteVersion.current === requestVersion) setQuoteError(error);
      } finally {
        if (quoteVersion.current === requestVersion) setQuoteLoading(false);
      }
    }, 350);
    return () => { clearTimeout(timer); quoteVersion.current += 1; };
  }, [open, hasPaymentMethod, validItems, currentSignature, isLocked, paymentState.hasUncertainOutcome, quoteIsCurrent, quoteRequest, quoteRetry]);

  const submitCheckout = async () => {
    if (
      submitting.current ||
      mutation.isPending ||
      paymentState.creating ||
      paymentState.hasUncertainOutcome
    )
      return;
    submitting.current = true;
    let payload = frozenCheckout;
    let cashRequestStarted = false;

    try {
      if (!payload) {
        const values = await form.validateFields();
        if (!quoteIsCurrent || !customerValid || !values.paymentMethod || !validItems) return;
        const request = buildRentalCheckout(values, selectedCustomer, quote, createRentalRequestId());
        if (!request) return;
        if (values.paymentMethod === "QR") {
          await paymentState.startQr(request);
          quoteVersion.current += 1;
          setQuote(null); setQuoteSignature(null); setSelectedCustomer(null);
          form.resetFields();
          onSuccess();
          return;
        }
        payload = freezeCheckoutPayload({
          ...request,
          collectionConfirmed: true,
        });
        setFrozenCheckout(payload);
      }
      mutation.reset();
      cashRequestStarted = true;
      mutation.mutate(payload, {
        onSuccess: () => {
          setFrozenCheckout(null);
          setQuote(null);
          setQuoteSignature(null);
          setSelectedCustomer(null);
          form.resetFields();
          onSuccess();
        },
        onError: (error) => {
          applyRentalFieldErrors(form, error);
          if (!isRentalRequestOutcomeUncertain(error)) {
            quoteVersion.current += 1;
            setFrozenCheckout(null);
            setQuote(null);
            setQuoteSignature(null);
            form.setFieldValue("collectionConfirmed", false);
            setQuoteRetry((value) => value + 1);
          }
        },
        onSettled: () => {
          submitting.current = false;
        },
      });
    } catch (error) {
      if (error?.response) applyRentalFieldErrors(form, error);
    } finally {
      if (!cashRequestStarted) submitting.current = false;
    }
  };

  const close = () => {
    if (
      !isLocked &&
      !mutation.isPending &&
      !paymentState.creating &&
      !paymentState.hasUncertainOutcome
    ) {
      quoteVersion.current += 1;
      setQuote(null); setQuoteSignature(null); setQuoteError(null); setQuoteLoading(false);
      setSelectedCustomer(null); setCustomerSearch(""); setDebouncedCustomerSearch(""); setCustomerPage(1);
      form.resetFields();
      onClose();
    }
  };

  const popupRender = (originNode) => (
    <div>
      {originNode}
      <div
        className="rental-product-pagination"
        onMouseDown={(event) => event.stopPropagation()}
      >
        <span>
          Trang {pageIndex}/{Math.max(1, productsQuery.data?.totalPages || 1)}
        </span>
        <Pagination
          simple
          size="small"
          current={pageIndex}
          pageSize={PRODUCT_PAGE_SIZE}
          total={productsQuery.data?.totalCount || 0}
          disabled={productsQuery.isLoading || isLocked}
          onChange={setPageIndex}
        />
      </div>
    </div>
  );
  const optionRender = (option) => (
    <div className="rental-product-option">
      <span title={option.label}>{option.label}</span>
      <small>{option.data.stockLabel}</small>
    </div>
  );

  return (
    <Drawer
      rootClassName="rental-checkout-drawer"
      title="Tạo đơn thuê"
      open={open}
      onClose={close}
      closable={
        !mutation.isPending &&
        !isLocked &&
        !paymentState.creating &&
        !paymentState.hasUncertainOutcome
      }
      mask={{
        closable:
          !mutation.isPending &&
          !isLocked &&
          !paymentState.creating &&
          !paymentState.hasUncertainOutcome,
      }}
      size="large"
    >
      <Form
        form={form}
        layout="vertical"
        preserve={false}
        initialValues={{
          items: [{ quantity: 1 }],
          collectionConfirmed: false,
        }}
        onFinish={submitCheckout}
        disabled={isLocked || paymentState.hasUncertainOutcome}
        onValuesChange={(changed) => {
          if (Object.prototype.hasOwnProperty.call(changed, "items"))
            clearQuote();
          else if (Object.keys(changed).some((key) => key !== "collectionConfirmed"))
            form.setFieldValue("collectionConfirmed", false);
        }}
      >
        {mutation.error && (
          <Alert
            className="service-inline-error"
            type="error"
            showIcon
            message="Không thể xác nhận xuất đồ"
            description={
              isLocked
                ? "Kết quả thu tiền chưa xác định. Hãy thử lại đúng yêu cầu đã được giữ nguyên."
                : getRentalErrorMessage(
                    mutation.error,
                    "Máy chủ không thể xác nhận đơn thuê.",
                  )
            }
          />
        )}
        {paymentState.creationError && (
          <Alert
            className="service-inline-error"
            type="error"
            showIcon
            message="Không thể tạo yêu cầu QR"
            description={
              paymentState.hasUncertainOutcome
                ? "Kết quả tạo QR chưa xác định. Không tạo yêu cầu mới trước khi thử lại cùng yêu cầu."
                : getRentalErrorMessage(
                    paymentState.creationError,
                    "Máy chủ không thể tạo yêu cầu QR.",
                  )
            }
            action={
              paymentState.hasUncertainOutcome ? (
                <Button
                  size="small"
                  onClick={() => {
                    void paymentState.retryCreate().catch(() => {});
                  }}
                >
                  Thử lại cùng yêu cầu
                </Button>
              ) : null
            }
          />
        )}
        {quoteError && (
          <Alert
            className="service-inline-error"
            type="error"
            showIcon
            message="Không thể tạo báo giá"
            description={getRentalErrorMessage(
              quoteError,
              "Máy chủ không thể tạo báo giá.",
            )}
            action={<Button size="small" onClick={() => { setQuoteError(null); setQuoteRetry((value) => value + 1); }}>Thử lại</Button>}
          />
        )}
        {isLocked && (
          <Alert
            className="service-inline-error"
            type="warning"
            showIcon
            message="Yêu cầu thu tiền đã được giữ nguyên"
            description="Bạn chỉ có thể thử lại cùng yêu cầu này. Không tạo yêu cầu mới khi kết quả trước đó chưa xác định."
          />
        )}
        <Form.List
          name="items"
          rules={[
            {
              validator: (_, value) => {
                const productIds = (value || [])
                  .map((item) => item?.productId)
                  .filter(Boolean);
                return productIds.length === new Set(productIds).size
                  ? Promise.resolve()
                  : Promise.reject(
                      new Error("Mỗi sản phẩm chỉ được chọn một lần."),
                    );
              },
            },
          ]}
        >
          {(fields, { add, remove }, { errors }) => (
            <>
              <div className="rental-checkout-items">
                <table aria-label="Sản phẩm thuê">
                  <thead>
                    <tr>
                      <th scope="col">Sản phẩm</th>
                      <th scope="col">Số lượng</th>
                    </tr>
                  </thead>
                  <tbody>
                    {fields.map((field, index) => {
                      const selectedProduct = productById.get(
                        formItems[index]?.productId,
                      );
                      return (
                        <tr key={field.key}>
                          <td className="rental-checkout-product-cell">
                            <div className="rental-checkout-product-control">
                              <Form.Item
                                name={[field.name, "productId"]}
                                rules={[
                                  {
                                    required: true,
                                    message: "Chọn sản phẩm cho thuê.",
                                  },
                                ]}
                              >
                                <Select
                                  aria-label={`Sản phẩm thuê ${index + 1}`}
                                  showSearch
                                  filterOption={false}
                                  onSearch={handleSearch}
                                  onChange={() => {
                                    const quantityPath = [
                                      "items",
                                      field.name,
                                      "quantity",
                                    ];
                                    if (form.getFieldValue(quantityPath) == null)
                                      form.setFieldValue(quantityPath, 1);
                                  }}
                                  optionRender={optionRender}
                                  popupRender={popupRender}
                                  placeholder="Tìm và chọn sản phẩm"
                                  options={options.filter((option) =>
                                    !formItems.some((item, itemIndex) =>
                                      itemIndex !== index && item?.productId === option.value,
                                    ),
                                  )}
                                  loading={productsQuery.isLoading}
                                  disabled={isPending || isLocked}
                                  notFoundContent={
                                    productsQuery.isError
                                      ? "Không thể tải sản phẩm."
                                      : "Không có sản phẩm đủ tồn kho."
                                  }
                                />
                              </Form.Item>
                              {fields.length > 1 && (
                                <Button
                                  type="text"
                                  danger
                                  icon={<DeleteOutlined />}
                                  aria-label={`Xóa sản phẩm thuê ${index + 1}`}
                                  title={`Xóa sản phẩm thuê ${index + 1}`}
                                  onClick={() => remove(field.name)}
                                  disabled={isLocked || isPending}
                                />
                              )}
                            </div>
                            <span className="rental-line-stock">
                              {selectedProduct
                                ? `Tồn hiện có: ${selectedProduct.stockQuantity}`
                                : "Chọn sản phẩm để xem tồn kho."}
                            </span>
                          </td>
                          <td className="rental-checkout-quantity-cell">
                            <Form.Item
                              name={[field.name, "quantity"]}
                              rules={[
                                { required: true, message: "Nhập số lượng." },
                                {
                                  type: "integer",
                                  min: 1,
                                  message: "Số lượng phải là số nguyên dương.",
                                },
                                {
                                  validator: (_, value) =>
                                    !selectedProduct ||
                                    value <= selectedProduct.stockQuantity
                                      ? Promise.resolve()
                                      : Promise.reject(
                                          new Error(
                                            "Số lượng không được vượt tồn kho hiện có.",
                                          ),
                                        ),
                                },
                              ]}
                            >
                              <InputNumber
                                aria-label={`Số lượng sản phẩm ${index + 1}`}
                                min={1}
                                precision={0}
                                className="service-full-width"
                                disabled={isPending || isLocked}
                              />
                            </Form.Item>
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
              <Form.ErrorList errors={errors} />
              <Button
                className="rental-add-line"
                icon={<PlusOutlined />}
                onClick={() => add({ quantity: 1 })}
                disabled={isPending || isLocked}
              >
                Thêm đồ
              </Button>
            </>
          )}
        </Form.List>
        <Form.Item label="Loại khách" name="customerType" rules={[{ required: true, message: "Chọn loại khách hàng." }]}>
          <Radio.Group disabled={isPending || isLocked || paymentState.hasUncertainOutcome} onChange={() => {
            setSelectedCustomer(null); setCustomerSearch(""); setDebouncedCustomerSearch(""); setCustomerPage(1);
            form.setFieldsValue({ customerName: undefined, customerPhone: undefined, collectionConfirmed: false });
          }}>
            <Radio value="WALK_IN">Khách vãng lai</Radio>
            <Radio value="REGISTERED">Khách quen</Radio>
          </Radio.Group>
        </Form.Item>
        {customerType === "REGISTERED" && <Form.Item label="Tài khoản khách hàng" required validateStatus={customerQuery.isError ? "error" : undefined}
          help={customerQuery.isError ? "Không tải được khách hàng. Hãy thử lại." : undefined}>
          <Select aria-label="Tìm khách hàng" showSearch filterOption={false} allowClear
            value={selectedCustomer?.id} searchValue={customerSearch}
            onSearch={(value) => { setCustomerSearch(value); setCustomerPage(1); }}
            onChange={(id) => {
              const customer = (customerQuery.data?.items || []).find((item) => item.id === id) || null;
              setSelectedCustomer(customer);
              form.setFieldsValue({ customerName: customer?.name || undefined, customerPhone: customer?.phone || undefined, collectionConfirmed: false });
            }}
            loading={customerQuery.isFetching || customerSearch !== debouncedCustomerSearch}
            disabled={isPending || isLocked || paymentState.hasUncertainOutcome}
            options={[...((customerSearch === debouncedCustomerSearch ? customerQuery.data?.items || [] : [])), ...(selectedCustomer && !(customerQuery.data?.items || []).some((item) => item.id === selectedCustomer.id) ? [selectedCustomer] : [])].map((item) => ({ value: item.id, label: `${item.name || "Chưa có tên"} · ${item.phone || "Chưa có số điện thoại"}` }))}
            placeholder="Tìm theo tên hoặc số điện thoại"
            notFoundContent={customerQuery.isError ? "Không thể tải khách hàng." : "Không tìm thấy khách hàng."}
            popupRender={(origin) => <div>{origin}<div className="rental-product-pagination" onMouseDown={(event) => event.stopPropagation()}>
              <span>Trang {customerPage}/{Math.max(1, customerQuery.data?.totalPages || 1)}</span>
              <Pagination simple size="small" current={customerPage} pageSize={20} total={customerQuery.data?.totalCount || 0} disabled={customerQuery.isFetching} onChange={setCustomerPage} />
              {customerQuery.isError && <Button size="small" onClick={() => customerQuery.refetch()}>Thử lại</Button>}
            </div></div>}
          />
          {!selectedCustomer && <span>Chọn tài khoản khách quen trước khi thanh toán.</span>}
        </Form.Item>}
        <Form.Item
          label="Tên khách hàng"
          name="customerName"
          hidden={!customerType || (customerType === "REGISTERED" && !selectedCustomer)}
          rules={[
            {
              required: true,
              whitespace: true,
              message: "Nhập tên khách hàng.",
            },
            { max: 255, message: "Tên không vượt quá 255 ký tự." },
          ]}
        >
          <Input readOnly={customerType === "REGISTERED" && Boolean(selectedCustomer?.name?.trim())} disabled={isPending || isLocked} />
        </Form.Item>
        <Form.Item
          label="Số điện thoại"
          name="customerPhone"
          hidden={!customerType || (customerType === "REGISTERED" && !selectedCustomer)}
          rules={[
            {
              required: true,
              whitespace: true,
              message: "Nhập số điện thoại.",
            },
            { max: 20, message: "Số điện thoại không vượt quá 20 ký tự." },
            {
              pattern: VIETNAMESE_MOBILE_PHONE_PATTERN,
              message: "Nhập số di động Việt Nam, bắt đầu bằng 0 hoặc +84.",
            },
          ]}
        >
          <Input
            inputMode="tel"
            autoComplete="tel"
            readOnly={customerType === "REGISTERED" && Boolean(selectedCustomer?.phone?.trim())}
            disabled={isPending || isLocked}
          />
        </Form.Item>
        <div className="rental-checkout-actions">
          <Form.Item
            label="Phương thức thu tiền"
            name="paymentMethod"
            rules={[{ required: true, message: "Chọn phương thức thu tiền." }]}
          >
            <Radio.Group
              disabled={
                isPending || isLocked || paymentState.hasUncertainOutcome
              }
            >
              <Radio value="CASH">Tiền mặt tại quầy</Radio>
              <Radio value="QR">Chuyển khoản QR</Radio>
            </Radio.Group>
          </Form.Item>
          {(quoteLoading || (hasPaymentMethod && validItems && !quoteIsCurrent && !quoteError && !isLocked && !paymentState.hasUncertainOutcome)) && <Alert type="info" showIcon message="Đang lấy báo giá..." />}
          {quoteIsCurrent && (
            <section className="rental-quote-preview" aria-label="Báo giá thuê">
              <div className="rental-quote-lines">
                {quote.items.map((item) => (
                  <div key={item.productId}>
                    <strong>{item.productName}</strong>
                    <span>
                      {item.quantity} x{" "}
                      {currencyFormatter.format(item.unitPrice)}
                    </span>
                    <span>
                      Phí thuê: {currencyFormatter.format(item.rentalFee)}
                    </span>
                    <span>
                      Cọc: {currencyFormatter.format(item.depositAmount)}
                    </span>
                  </div>
                ))}
              </div>
              <div className="rental-quote-totals">
                <span>
                  Phí thuê{" "}
                  <strong>
                    {currencyFormatter.format(quote.rentalFeeTotal)}
                  </strong>
                </span>
                <span>
                  Cọc hoàn lại (
                  {currencyFormatter.format(
                      quote.depositPerUnit,
                  )}
                  /đơn vị){" "}
                  <strong>
                    {currencyFormatter.format(quote.depositTotal)}
                  </strong>
                </span>
                <span>
                  Tổng cần thu{" "}
                  <strong>
                    {currencyFormatter.format(quote.totalToCollect)}
                  </strong>
                </span>
              </div>
            </section>
          )}
          <div className="rental-checkout-final-actions">
            {paymentMethod === "CASH" ? (
              <Form.Item
                name="collectionConfirmed"
                valuePropName="checked"
                rules={[
                  {
                    validator: (_, value) =>
                      value
                        ? Promise.resolve()
                        : Promise.reject(
                            new Error(
                              "Xác nhận đã thu đủ tiền mặt trước khi xuất đồ.",
                            ),
                          ),
                  },
                ]}
              >
                <Checkbox disabled={isPending || isLocked}>
                  Tôi xác nhận đã thu đủ tiền mặt theo báo giá và được phép xuất
                  đồ.
                </Checkbox>
              </Form.Item>
            ) : null}
            <Button
              className="admin-action-submit"
              type="primary"
              htmlType="submit"
              loading={mutation.isPending || paymentState.creating}
              disabled={
                isPending ||
                paymentState.hasUncertainOutcome ||
                (!isLocked && (!quoteIsCurrent || quoteLoading || !validItems || !customerValid || !paymentMethod || (paymentMethod === "CASH" && !collectionConfirmed)))
              }
            >
              {isLocked
                ? "Thử lại yêu cầu tiền mặt đã giữ"
                : paymentMethod === "QR"
                  ? "Tạo yêu cầu QR"
                  : "Xác nhận thu tiền mặt và xuất đồ"}
            </Button>
          </div>
        </div>
      </Form>
    </Drawer>
  );
}

const currencyFormatter = new Intl.NumberFormat("vi-VN", {
  style: "currency",
  currency: "VND",
});
