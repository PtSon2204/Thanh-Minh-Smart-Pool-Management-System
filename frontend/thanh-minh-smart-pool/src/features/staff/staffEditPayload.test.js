import test from "node:test";
import assert from "node:assert/strict";
import { buildProfilePayload } from "./staffEditPayload.js";

test("profile payload includes only changed fields and the complete snapshot", () => {
  const snapshot = { expectedUpdatedAt: "employee", expectedUserUpdatedAt: "user", expectedProfileUpdatedAt: null, expectedProfileExists: false, expectedLegalProfileVersion: 3 };
  const initial = { gender: "MALE", personalEmail: "old@example.test", address: "Old" };
  const result = buildProfilePayload({ ...initial, gender: "FEMALE", address: "", status: "Inactive" }, initial, snapshot);
  assert.deepEqual(result, { ...snapshot, details: { gender: "FEMALE", address: null } });
  assert.equal(buildProfilePayload(initial, initial, snapshot), null);
});

test("hidden bank and tax values are never sent by the simplified profile form", () => {
  const snapshot = { expectedUpdatedAt: "employee", expectedUserUpdatedAt: "user", expectedProfileUpdatedAt: null, expectedProfileExists: true, expectedLegalProfileVersion: 4 };
  const initial = {
    temporaryAddress: "Old address",
    bankName: "Synthetic Bank",
    bankAccountNumber: "123456789",
    taxIdentifierKind: "PERSONAL_ID",
    taxIdentifier: "079000000001",
  };
  const result = buildProfilePayload(
    {
      temporaryAddress: "New address",
      bankName: undefined,
      bankAccountNumber: undefined,
      taxIdentifierKind: undefined,
      taxIdentifier: undefined,
    },
    initial,
    snapshot,
  );
  assert.deepEqual(result.details, { temporaryAddress: "New address" });
});
