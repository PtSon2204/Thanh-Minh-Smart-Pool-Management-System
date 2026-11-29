import test from "node:test";
import assert from "node:assert/strict";
import { buildRentalCheckout, freezeCheckoutPayload, itemsSignature, validRentalItems } from "./checkoutPayload.js";

test("quote signature depends on items and validates quantities and duplicates", () => {
  const items = [{ productId: "a", quantity: 2 }];
  assert.equal(itemsSignature(items), itemsSignature([{ ...items[0], customerName: "ignored" }]));
  assert.notEqual(itemsSignature(items), itemsSignature([{ productId: "a", quantity: 3 }]));
  assert.equal(validRentalItems(items), true);
  assert.equal(validRentalItems([{ productId: "a", quantity: 0 }]), false);
  assert.equal(validRentalItems([...items, ...items]), false);
});

test("cash and QR share customer identity and freeze the original retry payload", () => {
  const quote = { items: [{ productId: "a", unitPrice: 12000 }] };
  const values = { customerName: " An ", customerPhone: "+84901234567", customerType: "REGISTERED", items: [{ productId: "a", quantity: 2 }] };
  const qr = buildRentalCheckout(values, { id: "customer-1" }, quote, "request-1");
  assert.deepEqual(qr, { requestId: "request-1", customerType: "REGISTERED", customerUserId: "customer-1", customerName: "An", customerPhone: "0901234567", items: [{ productId: "a", quantity: 2, expectedUnitPrice: 12000 }] });
  const cash = freezeCheckoutPayload({ ...qr, collectionConfirmed: true });
  values.items[0].quantity = 9;
  assert.equal(cash.items[0].quantity, 2);
  assert.equal(Object.isFrozen(cash.items[0]), true);
  assert.equal(cash.requestId, "request-1");
  const walkIn = buildRentalCheckout({ ...values, customerType: "WALK_IN" }, null, quote, "request-2");
  assert.equal("customerUserId" in walkIn, false);
  assert.equal(buildRentalCheckout(values, null, quote, "request-3"), null);
});
