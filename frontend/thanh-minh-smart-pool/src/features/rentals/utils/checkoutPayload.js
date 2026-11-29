export function itemsSignature(items) {
  return JSON.stringify((items || []).map(({ productId, quantity }) => ({ productId, quantity })));
}

export function validRentalItems(items) {
  return items.length > 0 && items.length <= 20 &&
    items.every((item) => item?.productId && Number.isInteger(item.quantity) && item.quantity >= 1 && item.quantity <= 100) &&
    new Set(items.map((item) => item.productId)).size === items.length &&
    items.reduce((total, item) => total + item.quantity, 0) <= 100;
}

export function buildRentalCheckout(values, selectedCustomer, quote, requestId) {
  const prices = new Map(quote.items.map((item) => [item.productId, item.unitPrice]));
  if (values.items.some((item) => !prices.has(item.productId))) return null;
  if (values.customerType === "REGISTERED" && !selectedCustomer?.id) return null;
  return {
    requestId,
    customerType: values.customerType,
    ...(values.customerType === "REGISTERED" ? { customerUserId: selectedCustomer.id } : {}),
    customerName: values.customerName.trim(),
    customerPhone: values.customerPhone.trim().replace(/^\+84/, "0"),
    items: values.items.map(({ productId, quantity }) => ({ productId, quantity, expectedUnitPrice: prices.get(productId) })),
  };
}

export function freezeCheckoutPayload(payload) {
  return Object.freeze({ ...payload, items: Object.freeze(payload.items.map((item) => Object.freeze({ ...item }))) });
}
