// Notifications on this device (Web Push): a real round trip through Chrome's own push service.
//   1. Not yet asked: the "Turn on notifications" strip in the shell at 375/768/1440, "Not now" snoozes it.
//   1b. The device's own question is asked on the first tap in the app; left open, closed or refused, the app says
//       what happened and what to do; allowed, the device is subscribed at once.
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
  await browser.defaultBrowserContext().clearPermissionOverrides();
  for (const [name, viewport] of Object.entries(viewports)) {
    const { page, consoleErrors, failedRequests } = await newPage(browser, viewport);
    // The person has not answered the device's question yet. (A browser without a window answers "no" by itself.)
    await page.evaluateOnNewDocument(() => { Notification.requestPermission = () => new Promise(() => {}); });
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

  // ---- 1b. The device's own question: asked on the first tap, and no answer is ever silent ----
  // The question itself belongs to the browser and cannot be pressed from here, so the page's call is replaced by one
  // the check answers: left open, closed, refused (the real permission is set to blocked) and allowed (set to allowed).
  {
    const context = browser.defaultBrowserContext();
    await context.clearPermissionOverrides();
    const { page, consoleErrors, failedRequests } = await newPage(browser, viewports.mobile);
    await page.exposeFunction("__grant", () => context.overridePermissions(BASE_URL, ["notifications"]));
    await page.evaluateOnNewDocument(() => {
      const open = [];
      window.__asked = 0; window.__answer = null;
      window.__close = (a) => open.splice(0).forEach((f) => f(a));
      window.__real = Notification.requestPermission.bind(Notification);
      Notification.requestPermission = async () => {
        window.__asked++;
        if (window.__answer === "granted") { await window.__grant(); return "granted"; }
        return window.__answer ?? new Promise((yes) => open.push(yes));
      };
    });
    const fresh = async () => {
      await page.goto(`${BASE_URL}/`, { waitUntil: "networkidle0" });
      await page.evaluate(() => ["ss-push-asked", "ss-push-dismissed", "ss-push-off"].forEach((k) => localStorage.removeItem(k)));
      await page.reload({ waitUntil: "networkidle0" });
      await page.waitForSelector("ss-push[data-key][data-user]");
      await sleep(1500);
    };
    // A tap on the page itself (its title), the way a person's first touch lands: a real, trusted tap.
    const tap = async () => { const box = await (await page.$("main h1, main h2, main")).boundingBox(); await page.mouse.click(box.x + 4, box.y + 4); await sleep(400); };
    const banner = 'ss-push[data-variant="banner"]';
    const closeInstallOffer = async () => { if (await page.$("ss-install-banner:not([hidden])")) await press(page, 'ss-install-banner [data-install-action="dismiss"]'); await sleep(300); };

    await fresh();
    check("nothing is asked before the person touches the app", (await page.evaluate(() => window.__asked)) === 0);
    await tap();
    check("the first tap in the app asks the device's own question", (await page.evaluate(() => window.__asked)) === 1);
    await tap();
    check("it is asked once, not on every tap", (await page.evaluate(() => window.__asked)) === 1);
    await closeInstallOffer();
    await press(page, `${banner} [data-push-action="enable"]`);
    await sleep(300);
    let s = await state(page, banner);
    check("“Turn on” while the question is open says where to look", s.note.includes("is asking") && (await page.evaluate(() => window.__asked)) === 1, s.note);
    await screenshot(page, "push-question-open-mobile");
    await page.evaluate(() => window.__close("default"));
    await sleep(500);

    await page.evaluate(() => { window.__answer = "default"; });
    await press(page, `${banner} [data-push-action="enable"]`);
    await page.waitForFunction((sel) => document.querySelector(sel + " [data-push-note]")?.textContent.includes("did not ask"), { timeout: 8000 }, banner).catch(() => {});
    s = await state(page, banner);
    check("a question that was closed is said, with what to do", s.note.includes("did not ask") && s.note.includes("Allow") && !s.hidden, s.note);
    check("the strip still fits the phone with the instruction in it", await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
    await screenshot(page, "push-question-closed-mobile");
    const before = await page.evaluate(() => window.__asked);
    await tap();
    check("a closed question is not repeated on the next tap", (await page.evaluate(() => window.__asked)) === before);

    // Allowed on the first tap: the device is subscribed and saved with nothing else to press.
    await fresh();
    await page.evaluate(() => { window.__answer = "granted"; });
    await tap();
    let endpoint = null;
    for (const end = Date.now() + 30000; Date.now() < end && !endpoint; await sleep(500)) endpoint = await page.evaluate(async () => (await (await navigator.serviceWorker.getRegistration())?.pushManager.getSubscription())?.endpoint ?? null);
    check("allowed on the first tap: the device is subscribed", !!endpoint && (await page.evaluate(() => window.__asked)) === 1, `${endpoint ? new URL(endpoint).host : "none"}, asked ${await page.evaluate(() => window.__asked)}, permission ${await page.evaluate(() => Notification.permission)}`);
    await page.waitForFunction(() => (localStorage.getItem("ss-push-saved") || "").includes("|https://"), { timeout: 15000 }).catch(() => {});
    check("and saved for the signed-in person", await page.evaluate(() => (localStorage.getItem("ss-push-saved") || "").includes("|https://")));

    // Allowed after pressing "Turn on" on the strip: the strip stays to say that it worked.
    await context.clearPermissionOverrides();
    await fresh();
    await page.evaluate(() => { window.__answer = "granted"; });
    await closeInstallOffer();
    await page.waitForSelector(`${banner}:not([hidden]) [data-push-action="enable"]`, { timeout: 15000 }).catch(() => {});
    await press(page, `${banner} [data-push-action="enable"]`);
    await page.waitForFunction((sel) => /Notifications are on for this device/.test(document.querySelector(sel + " [data-push-note]")?.textContent ?? ""), { timeout: 30000 }, banner).catch(() => {});
    s = await state(page, banner);
    check("“Turn on” then Allow: the strip stays and says notifications are on", s && !s.hidden && s.note.includes("Notifications are on for this device"), JSON.stringify(s));
    await screenshot(page, "push-turned-on-mobile");
    // The permission is taken away again below, which ends this subscription in the browser only: tell the server
    // too, so the later "forgotten device" step starts from one device.
    await page.evaluate(async () => {
      const made = await (await navigator.serviceWorker.getRegistration())?.pushManager.getSubscription();
      if (made) await fetch("/account/push/off", { method: "POST", credentials: "same-origin", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ endpoint: made.endpoint }) });
    });

    // Refused: the strip and Profile say how to allow notifications; there is no button that could only fail.
    // (A browser without a window answers the real question with "no" by itself, which is exactly this case.)
    await context.clearPermissionOverrides();
    await fresh();
    await page.evaluate(() => { window.__answer = "default"; return window.__real(); }).catch(() => {});
    check("(the test browser refused the real question)", (await page.evaluate(() => Notification.permission)) === "denied", await page.evaluate(() => Notification.permission));
    await page.reload({ waitUntil: "networkidle0" });
    await sleep(1500);
    await closeInstallOffer();
    await page.waitForSelector(`${banner}:not([hidden])`, { timeout: 15000 }).catch(() => {});
    s = await state(page, banner);
    check("blocked: the strip says so and how to allow them", s && !s.hidden && s.modes.some((m) => m.startsWith("Notifications are blocked")) && s.modes.some((m) => m.includes("choose Notifications, then Allow")) && !s.modes.includes("Turn on"), JSON.stringify(s));
    await tap();
    check("blocked: no question is asked", (await page.evaluate(() => window.__asked)) === 0);
    await screenshot(page, "push-blocked-mobile");
    await page.goto(`${BASE_URL}/profile`, { waitUntil: "networkidle0" });
    await page.waitForSelector("ss-push.push-device [data-push-mode=blocked]:not([hidden])", { timeout: 15000 }).catch(() => {});
    const p = await state(page, "ss-push.push-device");
    check("blocked: Profile says how to allow them", p && p.modes.some((m) => m.includes("choose Notifications, then Allow")) && !p.modes.includes("Turn on notifications"), JSON.stringify(p));

    errors.push(...consoleErrors.map((e) => `question: ${e}`), ...failedRequests.map((e) => `question: ${e}`));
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
