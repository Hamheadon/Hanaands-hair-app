import assert from "node:assert/strict";

const project = "demo-hair-security";
const root = "http://127.0.0.1:29091";
const encode = value => Buffer.from(JSON.stringify(value)).toString("base64url");
function token(uid, admin = false) {
  const now = Math.floor(Date.now() / 1000);
  return `${encode({alg: "none", typ: "JWT"})}.${encode({
    iss: `https://securetoken.google.com/${project}`, aud: project,
    sub: uid, user_id: uid, iat: now, exp: now + 3600,
    firebase: {sign_in_provider: "password"}, ...(admin ? {admin: true} : {})
  })}.`;
}
async function check(path, user, expected, method = "GET", data, query = "") {
  const url = `${root}/${path}.json?ns=${project}-default-rtdb${user && user !== "owner" ? `&auth=${user}` : ""}${query}`;
  const headers = user === "owner" ? {authorization: "Bearer owner"} : {};
  if (data !== undefined) headers["content-type"] = "application/json";
  const response = await fetch(url, {method, headers, body: data === undefined ? undefined : JSON.stringify(data)});
  assert.equal(response.status, expected, `${method} ${path}: ${await response.text()}`);
}
const customer = token("customer"), victim = token("victim");
const owner = token("owner", true), fakeAdmin = token("victim", true), backend = token("backend");
const ownerWithoutClaim = token("owner");
await check("", "owner", 200, "PUT", {
  admin_user: "owner", backend_user: "backend",
  server_data: {backend_url: "https://example.invalid", internal: "private"},
  HairDos: {style: {Name: "Style", Duration: 60, Price: 50}},
  policies: ["Policy"], feedHeading: "Welcome",
  BlackListedDates: {day: {Reason: "Closed"}},
  users: {customer: {Uid: "customer", Username: "customer"}},
  Appointments: {a: {CustomerID: "customer", StartTime: 100, EndTime: 200}},
  appointment_receipts: {a: "receipt"}, payment_intents: {customer: {a: "pi"}},
  Bookmarks: {customer: {one: {ID: "one"}}},
  chats: {c: {CustomerID: "customer", chatID: "c"}},
  chat_redirects: {retired: {CustomerID: "customer", chatID: "c"}},
  fcm_data: {customer: {tokens: ["private"]}}, refund_requests: ["a"]
});
await check("", customer, 401);
await check("HairDos", null, 200);
await check("policies", null, 200);
await check("feedHeading", null, 200);
for (const user of [null, customer, ownerWithoutClaim, fakeAdmin, backend]) {
  await check("feedHeading", user, 401, "PUT", "Not allowed");
  await check("policies/0", user, 401, "PUT", "Not allowed");
}
await check("feedHeading", owner, 401, "PUT", 123);
await check("feedHeading", owner, 401, "PUT", "x".repeat(121));
await check("feedHeading", owner, 200, "PUT", "Salon updates");
await check("policies", owner, 401, "PUT", "Not a list");
await check("policies", owner, 401, "PUT", {other: "Not a list item"});
await check("policies", owner, 401, "PUT", ["Valid", ""]);
await check("policies", owner, 200, "PUT", ["Policy", "New announcement"]);
await check("policies/1", owner, 200, "PUT", "Edited announcement");
await check("policies/1", owner, 200, "DELETE");
await check("policies", owner, 200, "DELETE");
await check("BlackListedDates", null, 200);
await check("server_data/backend_url", null, 200);
await check("server_data", customer, 401);
await check("server_data/internal", customer, 401);
await check("server_data/backend_url", owner, 401, "PUT", "https://untrusted.invalid");
await check("unknown", customer, 401, "PUT", "unexpected");
await check("users", null, 401);
await check("users", customer, 200, "GET", undefined, '&orderBy="Username"&equalTo="customer"');
await check("users/customer/Username", customer, 200, "PUT", "renamed");
await check("users/customer/Username", victim, 401, "PUT", "changed-by-other-user");
await check("users/victim", backend, 200, "PUT", {Uid: "victim", Username: "victim"});
await check("HairDos/style/Name", customer, 401, "PUT", "Not allowed");
await check("HairDos/style/Name", ownerWithoutClaim, 401, "PUT", "Not allowed");
await check("HairDos/style/Name", fakeAdmin, 401, "PUT", "Not allowed");
await check("HairDos/style/Name", owner, 200, "PUT", "Edited style");
await check("BlackListedDates/day/Reason", customer, 401, "PUT", "Not allowed");
await check("BlackListedDates/day/Reason", owner, 200, "PUT", "Holiday");
await check("admin_user", customer, 200);
await check("admin_user", null, 401);
await check("backend_user", customer, 401);
await check("admin_user", customer, 401, "PUT", "victim");
await check("backend_user", backend, 401, "PUT", "victim");
await check("users/customer", customer, 401, "PUT", {Uid: "victim", Username: "customer"});
await check("Appointments", customer, 401);
await check("Appointments", customer, 200, "GET", undefined, '&orderBy="CustomerID"&equalTo="customer"');
await check("Appointments", victim, 401, "GET", undefined, '&orderBy="CustomerID"&equalTo="customer"');
await check("Appointments/a", customer, 200);
await check("Appointments/a", victim, 401);
await check("Appointments/a", fakeAdmin, 401);
await check("Appointments", owner, 200);
await check("Appointments", ownerWithoutClaim, 401);
await check("Appointments", backend, 200);
await check("Appointments/a", customer, 401, "DELETE");
await check("Appointments/a", owner, 401, "DELETE");
await check("Appointments/new", backend, 200, "PUT", {CustomerID: "customer", StartTime: 300, EndTime: 400});
await check("appointment_receipts/a", customer, 200);
await check("appointment_receipts/a", victim, 401);
await check("appointment_receipts/a", owner, 200);
await check("appointment_receipts/a", customer, 401, "PUT", "forged");
await check("appointment_receipts/a", backend, 200, "PUT", {receipt_url: "https://example.invalid/receipt"});
await check("payment_intents/customer/a", customer, 401);
await check("payment_intents/customer/a", backend, 200);
await check("refund_requests", customer, 401);
await check("refund_requests", owner, 200);
await check("fcm_data/customer", victim, 401);
await check("fcm_data/customer", owner, 401);
await check("fcm_data/customer", null, 401);
await check("fcm_data/customer/tokens", customer, 200, "PUT", ["own-device"]);
await check("fcm_data/customer", backend, 200);
await check("Bookmarks/customer", customer, 200);
await check("Bookmarks/customer", victim, 401);
await check("Bookmarks/customer", owner, 401);
await check("Bookmarks/customer/one", customer, 200, "PUT", {ID: "one", HasBeenAddedToCalendar: true});
await check("Bookmarks/customer/one", backend, 200, "DELETE");
await check("chats", customer, 200, "GET", undefined, '&orderBy="CustomerID"&equalTo="customer"');
await check("chats/c", customer, 200);
await check("chat_redirects/retired/chatID", customer, 200);
await check("chat_redirects/retired/chatID", owner, 200);
await check("chat_redirects/unmerged/chatID", customer, 200);
await check("chat_redirects/retired/chatID", victim, 401);
await check("chat_redirects/retired/chatID", ownerWithoutClaim, 401);
await check("chat_redirects/retired/chatID", owner, 401, "PUT", "other");
await check("chats/retired/CustomerID", customer, 401, "PUT", "customer");
await check("chats/retired/CustomerID", owner, 401, "PUT", "customer");
await check("chats/retired/chatID", owner, 401, "PUT", "retired");
await check("chats/retired/membersLastOpened/admin", owner, 401, "PUT", 100);
await check("chats/retired/messages/reply", owner, 401, "PUT", {
  text: "Stale reply", senderID: "owner", messageID: "reply", chatID: "retired", creationStamp: 100,
});
await check("chats", customer, 401);
await check("chats/c", victim, 401);
await check("chats/c", fakeAdmin, 401);
await check("chats/c/CustomerID", customer, 401, "PUT", "victim");
await check("chats/c", customer, 401, "PUT", {CustomerID: "victim"});
await check("chats/victim-chat/CustomerID", fakeAdmin, 401, "PUT", "customer");
await check("chats/new/CustomerID", customer, 200, "PUT", "customer");
await check("chats/new/chatID", customer, 200, "PUT", "new");
const message = {senderID: "customer", text: "hello", messageID: "m", chatID: "c", creationStamp: 100};
await check("chats/c/messages/m", victim, 401, "PUT", message);
await check("chats/c/messages/m", customer, 401, "PUT", {...message, senderID: "owner"});
await check("chats/c/messages/m", customer, 200, "PUT", message);
await check("chats/c/messages/m", customer, 200, "PUT", message);
await check("chats/c/messages/m", customer, 401, "PUT", {...message, text: "rewritten"});
await check("chats/c/messages/m", customer, 401, "PUT", {...message, extra: "unexpected"});
await check("chats/c/messages/m", customer, 401, "DELETE");
await check("chats/c/messages/m", owner, 401, "PUT", {...message, senderID: "owner"});
await check("chats/c/messages/reply", owner, 200, "PUT", {
  senderID: "owner", text: "reply", messageID: "reply", chatID: "c", creationStamp: 101
});
await check("chats/c/messages/invalid-chat", customer, 401, "PUT", {...message, messageID: "invalid-chat", chatID: "other"});
await check("chats/c/membersLastOpened/customer", customer, 200, "PUT", 100);
await check("chats/c/membersLastOpened/admin", customer, 401, "PUT", 100);
await check("chats/c/membersLastOpened/admin", owner, 200, "PUT", 100);
await check("chats/c/membersLastOpened/admin", ownerWithoutClaim, 401, "PUT", 100);
await check("chats/c/membersLastOpened/victim", victim, 401, "PUT", 100);
await check("chats/c/membersLastOpened/customer", owner, 401, "PUT", 100);
await check("account_deletions/customer", customer, 401, "PUT", {started_at: 100});
await check("account_deletions/customer", "owner", 200, "PUT", {started_at: 100});
await check("account_deletions/customer", owner, 401);
const lateAppointment = {CustomerID: "customer", StartTime: 300, EndTime: 400};
await check("Appointments/late", backend, 401, "PUT", lateAppointment);
await check("Appointments", backend, 401, "PATCH", {late: lateAppointment});
await check("Appointments/a/EndTime", backend, 401, "PUT", 250);
await check("appointment_receipts/a", backend, 401, "PUT", "late receipt");
await check("payment_intents/customer/late", backend, 401, "PUT", "pi");
await check("Appointments/a", backend, 200, "DELETE");
await check("appointment_receipts/a", backend, 401, "PUT", "orphan receipt");
await check("payment_intents/customer", backend, 200, "DELETE");
await check("Appointments/other", backend, 200, "PUT", {...lateAppointment, CustomerID: "victim"});
await check("appointment_receipts/other", backend, 200, "PUT", "receipt");
await check("payment_intents/victim/other", backend, 200, "PUT", "pi");
await check("users/customer/Username", customer, 401, "PUT", "recreated");
await check("Bookmarks/customer/new", customer, 401, "PUT", {ID: "new"});
await check("fcm_data/customer/tokens", customer, 401, "PUT", ["device"]);
await check("chats/deleted/CustomerID", customer, 401, "PUT", "customer");
await check("chats/deleted/CustomerID", owner, 401, "PUT", "customer");
console.log("Realtime Database rule checks passed");

async function storageCheck(path, user, expected, method = "GET") {
  const bucket = `${project}.appspot.com`;
  const url = method === "POST"
    ? `http://127.0.0.1:29199/v0/b/${bucket}/o?uploadType=media&name=${encodeURIComponent(path)}`
    : `http://127.0.0.1:29199/v0/b/${bucket}/o/${encodeURIComponent(path)}${method === "META" ? "" : "?alt=media"}`;
  const headers = user ? {authorization: `Bearer ${user}`} : {};
  const response = await fetch(url, {method: method === "META" ? "GET" : method, headers, body: method === "POST" ? "image" : undefined});
  assert.equal(response.status, expected, `${method} ${path}: ${await response.text()}`);
}
for (const user of [null, customer, victim, owner, backend]) {
  await storageCheck("users/customer/pfp.png", user, 403);
  await storageCheck("users/customer/pfp.png", user, 403, "META");
  await storageCheck("users/customer/pfp.png", user, 403, "POST");
  await storageCheck("users/customer/pfp.png", user, 403, "DELETE");
}
await storageCheck("meta/logo.png", customer, 403, "POST");
await storageCheck("meta/logo.png", ownerWithoutClaim, 403, "POST");
await storageCheck("meta/logo.png", owner, 200, "POST");
await storageCheck("meta/logo.png", null, 200);
await storageCheck("HairDos/style.png", customer, 403, "POST");
await storageCheck("HairDos/style.png", owner, 200, "POST");
await storageCheck("HairDos/style.png", null, 200);
await storageCheck("HairDos/style.png", customer, 403, "DELETE");
await storageCheck("HairDos/style.png", owner, 204, "DELETE");
await storageCheck("other/file", owner, 403, "POST");
console.log("Storage rule checks passed");
