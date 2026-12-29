// Notifications on this device (Web Push): a real round trip through Chrome's own push service.
//   1. Not yet asked: the "Turn on notifications" strip in the shell at 375/768/1440, "Not now" snoozes it.
//   2. Allowed: the device subscribes and is saved; Profile shows "This device — On".
//   3. "Send a test" and a real announcement both arrive as system notifications with the right link.
//   4. "Turn off" stops them; signing out removes the device's subscription.
// Needs the API (:5080) and web (:5090) running with the demo data, and an internet connection (Chrome's push
// service). Run: node puppeteer/push-notifications.mjs   (HEADED=1 shows the window)
import { BASE_URL, launch, newPage, signIn, users, viewports, screenshot, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
/** Clicks through the DOM: at phone width the floating tab bar can sit over a button near the bottom of the screen. */
const press = (page, selector) => page.$eval(selector, (el) => el.click());
const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };

async function setPermission(browser, setting) {
  const cdp = await browser.target().createCDPSession();
  await cdp.send("Browser.setPermission", { permission: { name: "notifications" }, setting, origin: BASE_URL });
  await cdp.detach();
}

/** What the page's custom element shows: which parts are visible. */
const state = (page, selector) => page.evaluate((sel) => {
  const el = document.querySelector(sel);
  if (!el) return null;
  const visible = (c) => !c.hidden && c.getClientRects().length > 0;
  return {
    hidden: el.hidden,
    modes: [...el.querySelectorAll("[data-push-mode]")].filter(visible).map((c) => c.textContent.trim()),
    note: el.querySelector("[data-push-note]")?.textContent ?? "",
    permission: Notification.permission,
  };
}, selector);

const shown = (page) => page.evaluate(async () => {
  const reg = await navigator.serviceWorker.ready;
  return (await reg.getNotifications()).map((n) => ({ title: n.title, body: n.body, link: n.data && n.data.link, tag: n.tag, icon: n.icon }));
});
const waitForNotification = async (page, match, ms = 20000) => {
  for (const end = Date.now() + ms; Date.now() < end; await sleep(500)) {
    const found = (await shown(page)).find(match);
    if (found) return found;
  }
  return null;
};

async function announce(title) {
  const login = await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email: users.admin, password: demoPassword(), institutionCode: null, client: "e2e" }) });
  if (!login.ok) throw new Error(`admin sign-in failed: ${login.status}`);
  const { accessToken } = await login.json();
  const headers = { "Content-Type": "application/json", Authorization: `Bearer ${accessToken}` };
  const made = await fetch(`${API}/api/v1/announcements`, { method: "POST", headers, body: JSON.stringify({ title, body: "Browser check: please ignore.", audience: "Students", batchId: null }) });
  if (!made.ok) throw new Error(`announcement failed: ${made.status} ${await made.text()}`);
  const { id } = await made.json();
  return () => fetch(`${API}/api/v1/announcements/${id}`, { method: "DELETE", headers });
}

const browser = await launch();
const errors = [];
try {
  // ---- 1. Not yet asked: the strip offers to turn notifications on ----
  await setPermission(browser, "prompt");
  for (const [name, viewport] of Object.entries(viewports)) {
    const { page, consoleErrors, failedRequests } = await newPage(browser, viewport);
    await signIn(page, users.student);
    // One strip at a time: while the app can still be installed that offer comes first, and this one follows it.
    await sleep(1500);
    if (await page.$("ss-install-banner:not([hidden])")) {
      check(`${name}: the install offer comes first`, (await state(page, 'ss-push[data-variant="banner"]')).hidden);
      await page.click('ss-install-banner [data-install-action="dismiss"]');
    }
    await page.waitForSelector('ss-push[data-variant="banner"]:not([hidden])', { timeout: 15000 }).catch(() => {});
    const s = await state(page, 'ss-push[data-variant="banner"]');
    check(`${name}: the strip offers notifications before permission was asked`, s && !s.hidden && s.permission === "default", JSON.stringify(s));
    const box = await page.evaluate(() => { const b = document.querySelector('ss-push[data-variant="banner"] [data-push-action="enable"]').getBoundingClientRect(); return { h: b.height, right: b.right, vw: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth }; });
    check(`${name}: the button fits and is large enough to tap`, box.h >= (viewport.width < 1024 ? 44 : 36) && box.right <= box.vw && !box.overflow, JSON.stringify(box));
    await screenshot(page, `push-banner-${name}`);
    if (name === "mobile") {
      await page.goto(`${BASE_URL}/profile`, { waitUntil: "networkidle0" });
      await page.waitForSelector("ss-push.push-device [data-push-action=enable]:not([hidden])", { timeout: 15000 }).catch(() => {});
      const p = await state(page, "ss-push.push-device");
      check("profile: this device is Off with a button to turn it on", p && p.modes.includes("Off") && p.modes.includes("Turn on notifications"), JSON.stringify(p));
      await screenshot(page, "push-profile-off-mobile");
      await page.click('ss-push[data-variant="banner"] [data-push-action="dismiss"]');
      await page.reload({ waitUntil: "networkidle0" });
      await sleep(800);
      check("“Not now” keeps the strip away", (await state(page, 'ss-push[data-variant="banner"]')).hidden);
      await page.evaluate(() => localStorage.removeItem("ss-push-dismissed"));
    }
    errors.push(...consoleErrors.map((e) => `${name}: ${e}`), ...failedRequests.map((e) => `${name}: ${e}`));
    await page.close();
  }

  // ---- 2. Allowed: the device subscribes and is saved ----
  await browser.defaultBrowserContext().overridePermissions(BASE_URL, ["notifications"]);
  const { page, consoleErrors, failedRequests } = await newPage(browser, viewports.mobile);
  await page.goto(`${BASE_URL}/profile`, { waitUntil: "networkidle0" });
  await page.waitForSelector("ss-push.push-device [data-push-action=test]:not([hidden])", { timeout: 30000 }).catch(() => {});
  let p = await state(page, "ss-push.push-device");
  check("allowed: this device is On", p && p.modes.includes("On") && p.modes.includes("Send a test"), JSON.stringify(p));
  const endpoint = await page.evaluate(async () => (await (await navigator.serviceWorker.ready).pushManager.getSubscription())?.endpoint ?? null);
  check("the browser holds a subscription at its push service", !!endpoint && /^https:\/\/(fcm\.googleapis\.com|[a-z0-9.-]+\.push\.(apple\.com|services\.mozilla\.com))\//.test(endpoint), endpoint ? new URL(endpoint).host : "none");
  check("the strip is gone once notifications are on", (await state(page, 'ss-push[data-variant="banner"]')).hidden);
  await screenshot(page, "push-profile-on-mobile");
  await page.setViewport(viewports.desktop);
  await screenshot(page, "push-profile-on-desktop");
  await page.setViewport(viewports.mobile);

  // ---- 3. A test message and a real notification arrive ----
  // The first message to a brand-new browser profile can be accepted by Chrome's push service and still never be
  // handed to the browser (it has only just connected), or the service may not know the new device yet. A person
  // would press the button again, so the check does too, and says how many presses it took.
  const sendTest = async () => {
    await page.waitForFunction(() => !document.querySelector("ss-push.push-device [data-push-note]")?.textContent, { timeout: 15000 }).catch(() => {});
    await press(page, "ss-push.push-device [data-push-action=test]");
    await page.waitForFunction(() => document.querySelector("ss-push.push-device [data-push-note]")?.textContent, { timeout: 20000 }).catch(() => {});
    return (await state(page, "ss-push.push-device")).note;
  };
  const started = Date.now();
  let test = null, sends = 0, said = "";
  while (!test && sends < 4) {
    said = await sendTest();
    sends++;
    console.log(`      (send ${sends}: ${said})`);
    if (said.startsWith("Sent.")) test = await waitForNotification(page, (n) => n.title === "Notifications are on", 25000);
  }
  check("“Send a test” says it was sent", said.startsWith("Sent."), said);
  console.log(`      (arrived after ${Math.round((Date.now() - started) / 1000)} s and ${sends} send${sends === 1 ? "" : "s"})`);
  check("the test arrives as a system notification", !!test, JSON.stringify(test));
  check("it carries the app icon and opens the notifications page", !!test && !!test.icon && test.link === "/notifications", JSON.stringify(test));

  const title = `Push check ${Date.now()}`;
  let remove = await announce(title);
  const real = await waitForNotification(page, (n) => n.title === title);
  check("an announcement arrives on the device", !!real, JSON.stringify(real));
  check("it has its text and a link inside the app", !!real && real.body.includes("please ignore") && typeof real.link === "string" && real.link.startsWith("/"), JSON.stringify(real));
  await remove();

  // ---- 3b. The server has forgotten this device (its push service once said it was gone): a test sets it up again ----
  const forget = await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email: users.student, password: demoPassword(), institutionCode: null, client: "e2e" }) });
  const removed = forget.ok && (await fetch(`${API}/api/v1/devices/remove`, { method: "POST", headers: { "Content-Type": "application/json", Authorization: `Bearer ${(await forget.json()).accessToken}` }, body: JSON.stringify({ token: endpoint }) })).ok;
  await page.evaluate(async () => (await (await navigator.serviceWorker.ready).getNotifications()).forEach((n) => n.close()));
  const healed = removed ? await sendTest() : "the device could not be removed";
  const fresh = await page.evaluate(async () => (await (await navigator.serviceWorker.ready).pushManager.getSubscription())?.endpoint ?? null);
  check("a forgotten device is set up again by “Send a test”", healed.includes("set up again") && !!fresh && fresh !== endpoint, healed);
  let again = null;
  for (let i = 0; i < 4 && !again; i++) if ((await sendTest()).startsWith("Sent.")) again = await waitForNotification(page, (n) => n.title === "Notifications are on", 25000);
  check("and the next test arrives on it", !!again, JSON.stringify(again));

  // ---- 4. Turn off, then sign out ----
  await press(page, "ss-push.push-device [data-push-action=disable]");
  await page.waitForSelector("ss-push.push-device [data-push-action=enable]:not([hidden])", { timeout: 15000 }).catch(() => {});
  p = await state(page, "ss-push.push-device");
  const after = await page.evaluate(async () => (await (await navigator.serviceWorker.ready).pushManager.getSubscription())?.endpoint ?? null);
  check("“Turn off”: Off, and the subscription is gone", p.modes.includes("Off") && after === null, JSON.stringify(p));
  const quiet = `Push quiet ${Date.now()}`;
  remove = await announce(quiet);
  await sleep(6000);
  check("nothing arrives after turning off", !(await shown(page)).some((n) => n.title === quiet));
  await remove();
  await page.reload({ waitUntil: "networkidle0" });
  await page.waitForSelector("ss-push.push-device [data-push-action=enable]:not([hidden])", { timeout: 15000 }).catch(() => {});
  await sleep(1500);
  p = await state(page, "ss-push.push-device");
  const still = await page.evaluate(async () => (await (await navigator.serviceWorker.ready).pushManager.getSubscription())?.endpoint ?? null);
  check("off is remembered on this device (no silent re-subscribe)", p.modes.includes("Off") && still === null, JSON.stringify(p));

  await press(page, "ss-push.push-device [data-push-action=enable]");
  await page.waitForSelector("ss-push.push-device [data-push-action=test]:not([hidden])", { timeout: 30000 }).catch(() => {});
  check("turned on again from Profile", (await state(page, "ss-push.push-device")).modes.includes("On"));
  let posted = null;
  page.on("request", (r) => { if (r.url().endsWith("/account/logout")) posted = r.postData() ?? ""; });
  await Promise.all([page.waitForNavigation({ waitUntil: "networkidle0" }), page.evaluate(() => document.querySelector('form[action="/account/logout"] button[type=submit]').click())]);
  check("sign-out tells the server which device to forget", !!posted && posted.includes("pushEndpoint="), posted ? "pushEndpoint sent" : "not sent");
  const left = await page.evaluate(async () => (await (await navigator.serviceWorker.ready).pushManager.getSubscription())?.endpoint ?? null);
  check("signed out: the device has no subscription", left === null, String(left));
  const silent = `Push signed out ${Date.now()}`;
  remove = await announce(silent);
  await sleep(6000);
  check("nothing arrives after signing out", !(await shown(page)).some((n) => n.title === silent));
  await remove();

  errors.push(...consoleErrors, ...failedRequests);
} finally {
  await browser.close();
}
console.log(errors.length ? `\nConsole errors / failed requests:\n  ${errors.join("\n  ")}` : "\nNo console errors or failed requests.");
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} checks passed.`);
process.exit(failed.length || errors.length ? 1 : 0);
