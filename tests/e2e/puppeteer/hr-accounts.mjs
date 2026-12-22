// HR & accounts (2026-12-22) in a real browser. A throw-away HR & accounts account is created through the API with
// fictional data (the admin's "Add team member"), then the script signs in as that person and checks: the menu shows
// money and HR pages only; every page opens at 1440 and 375 without overflow; admin-only pages are refused; a student's
// fees open on the money-only page; leave is recorded and a commission is added and paid through the screens. It also
// checks the admin's menu group and team page, and a teacher's "My leave". Fails on console errors or failed requests.
import { BASE_URL, launch, newPage, signIn, users, viewports, screenshot, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
const tag = Math.random().toString(36).slice(2, 8);
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
let failed = 0;
const check = (name, ok, detail = "") => { console.log(`${ok ? "PASS" : "FAIL"}  ${name}${ok || !detail ? "" : ` — ${detail}`}`); if (!ok) failed++; };

async function call(token, path, method = "GET", body) {
  const r = await fetch(`${API}/api/v1/${path}`, { method, headers: { "content-type": "application/json", ...(token ? { authorization: `Bearer ${token}` } : {}) },
    body: body ? JSON.stringify(body) : undefined });
  if (!r.ok) throw new Error(`${method} ${path} → ${r.status} ${await r.text()}`);
  return r.status === 204 ? null : r.json();
}
const login = async (email, password) => (await call(null, "auth/login", "POST", { email, password, clientName: "e2e" })).accessToken;

// The admin adds the team member; the person changes the one-time password (as the first sign-in makes them do).
const email = `hr-${tag}@horizon.example.test`;
const password = `Accounts-${tag}-1`;
const admin = await login(users.admin, demoPassword());
const created = await call(admin, "hr/team", "POST", { fullName: `Accounts ${tag} (Demo)`, email });
await call(await login(email, created.temporaryPassword), "me/password", "POST", { currentPassword: created.temporaryPassword, newPassword: password });

// A throw-away student who owes fees, so the Fees list has someone to open.
const student = (await call(admin, "students", "POST", { fullName: `Owing ${tag} (Demo Student)`, email: `hr-st-${tag}@horizon.example.test`, studentCode: `HR-${tag}`,
  schoolName: "Fictional Public School", timeZoneId: "Asia/Dubai" })).id;
const pkg = (await call(admin, `students/${student}/packages`, "POST", { hours: 10, price: 3000 })).id;

async function signInAs(page, who, pass) {
  await page.goto(`${BASE_URL}/login`, { waitUntil: "networkidle0" });
  await page.type("input[type=email], #email", who);
  await page.type("input[type=password]", pass);
  await Promise.all([page.waitForNavigation({ waitUntil: "networkidle0" }), page.click("button[type=submit]")]);
}
const overflow = (page) => page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
const h1 = (page) => page.evaluate(() => document.querySelector("main h1, h1")?.textContent?.trim() ?? "");
const text = (page) => page.evaluate(() => document.body.innerText);
async function setInput(page, selector, value) {
  await page.$eval(selector, (el) => { el.focus(); el.select?.(); });
  await page.keyboard.press("Backspace");
  await page.type(selector, String(value));
  await page.keyboard.press("Tab");
  await wait(200);
}
const setDate = (page, selector, iso) => page.$eval(selector, (el, v) => { el.value = v; el.dispatchEvent(new Event("change", { bubbles: true })); }, iso);
const clickText = async (page, selector, label) => {
  const done = await page.evaluate((s, l) => { const b = [...document.querySelectorAll(s)].find((x) => x.textContent.trim().startsWith(l) && !x.disabled); b?.click(); return !!b; }, selector, label);
  await wait(700);
  return done;
};

const pages = [
  ["/hr", "HR & accounts"], ["/admin/fees", "Fees"], ["/admin/finance", "Finance"], ["/admin/salaries", "Salaries"],
  ["/hr/commissions", "Commissions"], ["/hr/ad-spend", "Ad spend"], ["/hr/attendance", "Attendance"], ["/hr/leave", "Leave"], ["/leave", "My leave"],
];
const problems = [];
const browser = await launch();
try {
  for (const [name, vp] of [["desktop", viewports.desktop], ["mobile", viewports.mobile]]) {
    const { page, consoleErrors, failedRequests } = await newPage(browser, vp);
    await signInAs(page, email, password);
    check(`${name}: HR & accounts lands on its own home`, new URL(page.url()).pathname === "/hr", page.url());
    for (const [path, title] of pages) {
      await page.goto(`${BASE_URL}${path}`, { waitUntil: "networkidle0" });
      await wait(500);
      const [heading, wide] = [await h1(page), await overflow(page)];
      check(`${name}: ${path} opens (${title})`, heading === title && wide <= 0, `h1 "${heading}", overflow ${wide}px`);
      await screenshot(page, `hr${path.replaceAll("/", "-")}-${vp.width}`);
    }
    problems.push(...consoleErrors.map((e) => `${name}: ${e}`), ...failedRequests.map((e) => `${name}: ${e}`));
    await page.close();
  }

  {
    const { page, consoleErrors, failedRequests } = await newPage(browser, viewports.desktop);
    await signInAs(page, email, password);
    const menu = await page.evaluate(() => [...document.querySelectorAll(".nav a, .nav button")].map((a) => a.textContent.trim()).filter(Boolean));
    check("menu: money and HR entries only", ["Fees due", "Finance", "Salaries", "Commissions", "Ad spend", "Attendance", "Leave"].every((x) => menu.includes(x))
      && !["Students", "Teachers", "Settings", "Branding", "Website", "Messages", "Leads", "Calendar", "Exams"].some((x) => menu.includes(x)), menu.join(" | "));

    // Pages that are not theirs are refused (403 responses are expected here, so they are not collected as problems).
    const before = failedRequests.length;
    for (const path of ["/admin/students", "/admin/settings", "/admin/branding", "/hr/team", "/marketing/leads", "/sessions", "/messages", "/admin"]) {
      await page.goto(`${BASE_URL}${path}`, { waitUntil: "networkidle0" });
      const body = await text(page);
      check(`refused: ${path}`, /don.t have access|not allowed|permission|Access denied|Not available/i.test(body) || new URL(page.url()).pathname !== path, (await h1(page)) || body.slice(0, 80));
    }
    failedRequests.length = before;

    // Fees ▸ a student opens the money-only page, not the profile.
    await page.goto(`${BASE_URL}/admin/fees`, { waitUntil: "networkidle0" });
    const link = await page.$$eval(".fee-list a", (links) => links.map((a) => a.getAttribute("href")).find((h) => h.startsWith("/hr/students/")) ?? links[0]?.getAttribute("href") ?? null);
    check("fees: a student links to the money-only page", link === `/hr/students/${student}` || (!!link && link.startsWith("/hr/students/")), String(link));
    if (link) {
      await page.goto(`${BASE_URL}${link}`, { waitUntil: "networkidle0" });
      await wait(600);
      const body = await text(page);
      check("student money page: fees panel, no profile sections", (await page.$(".fee-panel")) !== null && !/Learning needs|School report|Notes about/i.test(body), body.slice(0, 120));
      await screenshot(page, "hr-student-money-1440");
    }
    await page.goto(`${BASE_URL}/admin/salaries`, { waitUntil: "networkidle0" });
    const tlink = await page.$eval("table a[href^='/hr/teachers/'], a[href^='/hr/teachers/']", (a) => a.getAttribute("href")).catch(() => null);
    check("salaries: a teacher links to the money-only page", !!tlink, String(tlink));
    if (tlink) {
      await page.goto(`${BASE_URL}${tlink}`, { waitUntil: "networkidle0" });
      await wait(600);
      check("teacher money page: salary panel", (await page.$("#pay")) !== null, await h1(page));
    }

    // Leave: record half a day for a teacher; it shows as approved.
    await page.goto(`${BASE_URL}/hr/leave`, { waitUntil: "networkidle0" });
    await clickText(page, "button", "Record leave");
    const who = await page.$$eval("#lv-who option", (o) => o.find((x) => x.textContent.includes("Teacher"))?.value);
    await page.select("#lv-who", who);
    const day = new Date(Date.now() + 86400000 * (120 + Math.floor(Math.random() * 200))).toISOString().slice(0, 10);
    await setDate(page, "#lv-f", day);
    await setDate(page, "#lv-t", day);
    await setInput(page, "#lv-r", `Dentist ${tag}`);
    await wait(300);
    await clickText(page, ".modal button.btn-primary, dialog button.btn-primary, .form-actions button.btn-primary", "Record leave");
    await wait(900);
    await clickText(page, "[role=tab], .pill-tabs button, button", "Approved");
    await wait(900);
    check("leave: recorded for a teacher and approved", (await text(page)).includes(`Dentist ${tag}`), "row not found");
    await screenshot(page, "hr-leave-recorded-1440");

    // Commission: add by hand, pay, and find it in Finance as a Commission expense.
    await page.goto(`${BASE_URL}/hr/commissions`, { waitUntil: "networkidle0" });
    await clickText(page, "button", "Add commission");
    const payee = await page.$$eval("#cm-who option", (o) => o.find((x) => x.value)?.value);
    await page.select("#cm-who", payee);
    await setInput(page, "#cm-a", "275");
    await setInput(page, "#cm-r", `Referral ${tag}`);
    await clickText(page, ".form-actions button.btn-primary", "Add commission");
    await wait(900);
    check("commission: added and waiting to be paid", (await text(page)).includes(`Referral ${tag}`), "row not found");
    const paid = await page.evaluate((label) => { const row = [...document.querySelectorAll("tbody tr")].find((r) => r.textContent.includes(label)); const b = row?.querySelector("button.btn-primary"); b?.click(); return !!b; }, `Referral ${tag}`);
    await wait(700);
    await clickText(page, ".form-actions button.btn-primary", "Record payment");
    await wait(1000);
    await clickText(page, "[role=tab], .pill-tabs button, button", "Paid");
    await wait(900);
    check("commission: paid", paid && (await text(page)).includes(`Referral ${tag}`), "not under Paid");
    await screenshot(page, "hr-commission-paid-1440");
    await page.goto(`${BASE_URL}/admin/finance`, { waitUntil: "networkidle0" });
    await wait(800);
    check("finance: the payment is counted as an expense", (await text(page)).includes(`Referral ${tag}`), "not in Finance");
    problems.push(...consoleErrors.map((e) => `flows: ${e}`), ...failedRequests.map((e) => `flows: ${e}`));
    await page.close();
  }

  {
    const { page, consoleErrors, failedRequests } = await newPage(browser, viewports.desktop);
    await signIn(page, users.admin);
    const menu = await page.evaluate(() => [...document.querySelectorAll(".nav a, .nav button")].map((a) => a.textContent.trim()));
    check("admin: menu has the HR & accounts group", menu.some((x) => x.startsWith("HR & accounts")), menu.join(" | "));
    await page.goto(`${BASE_URL}/hr/team`, { waitUntil: "networkidle0" });
    await wait(500);
    check("admin: team page lists the new account", (await text(page)).includes(email), await h1(page));
    await screenshot(page, "hr-team-1440");
    problems.push(...consoleErrors.map((e) => `admin: ${e}`), ...failedRequests.map((e) => `admin: ${e}`));
    await page.close();
  }

  {
    const { page, consoleErrors, failedRequests } = await newPage(browser, viewports.mobile);
    await signIn(page, users.teacher);
    await page.goto(`${BASE_URL}/leave`, { waitUntil: "networkidle0" });
    await wait(500);
    check("teacher: My leave opens on a phone", (await h1(page)) === "My leave" && (await overflow(page)) <= 0, await h1(page));
    await clickText(page, "button", "Ask for leave");
    check("teacher: the request form opens", (await page.$("#lv-f")) !== null && (await page.$("#lv-who")) === null);
    await screenshot(page, "hr-my-leave-375");
    const before = failedRequests.length;
    await page.goto(`${BASE_URL}/hr`, { waitUntil: "networkidle0" });
    check("teacher: cannot open HR & accounts", (await h1(page)) !== "HR & accounts", await h1(page));
    failedRequests.length = before;
    problems.push(...consoleErrors.map((e) => `teacher: ${e}`), ...failedRequests.map((e) => `teacher: ${e}`));
    await page.close();
  }

  // The public website's stylesheet turns on cross-page view transitions for every page; Chrome reports a skipped
  // transition in a headless tab as an error although nothing is wrong on the page.
  const unexplained = problems.filter((p) => !p.includes("ViewTransition"));
  check("no console errors or failed requests", unexplained.length === 0, unexplained.join(" | "));
} finally {
  await browser.close();
  // Leave nothing behind: the throw-away account is removed (or switched off, since it recorded a payment).
  for (const [path, method] of [[`students/${student}/packages/${pkg}/cancel`, "POST"], [`students/${student}`, "DELETE"], [`hr/team/${created.id}`, "DELETE"]])
    await call(admin, path, method).catch((e) => console.log(`INFO  cleanup: ${e.message}`));
}
process.exit(failed ? 1 : 0);
