// A changed password gives the browser a new session cookie and stops the old one (small notes, 2027-01-02).
//   1. The admin admits a student (API); the student signs in with the one-time password and must choose their own.
//   2. After choosing it the student home opens, and the browser holds a different session cookie than before.
//   3. A copy of the old cookie, in another browser profile, is sent to the sign-in page.
// The student made here is deleted at the end. It writes data, so it refuses any address but this machine.
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/password-change.mjs
import { BASE_URL, launch, newPage, users, viewports, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
if (!/^http:\/\/(localhost|127\.0\.0\.1)(:\d+)?$/.test(BASE_URL) || !/^http:\/\/(localhost|127\.0\.0\.1)(:\d+)?$/.test(API))
  throw new Error("This check creates and deletes a student: run it against this machine only.");
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail = "") => { results.push(ok); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };

const login = await (await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email: users.admin, password: demoPassword(), institutionCode: null, client: "e2e" }) })).json();
const headers = { Authorization: `Bearer ${login.accessToken}`, "Content-Type": "application/json" };
const tag = Math.random().toString(36).slice(2, 8);
const email = `cookie-${tag}@horizon.example.test`;
const made = await (await fetch(`${API}/api/v1/students`, { method: "POST", headers,
  body: JSON.stringify({ fullName: `Cookie ${tag} (Demo Student)`, email, studentCode: `CK-${tag}`, timeZoneId: "Asia/Dubai" }) })).json();
if (!made.id) throw new Error(`The student was not created: ${JSON.stringify(made)}`);
const sessionCookie = async (page) => (await page.browserContext().cookies(BASE_URL)).find((c) => c.name === "ss_session");

const browser = await launch();
try {
  const { page, consoleErrors: refused } = await newPage(browser, viewports.mobile);
  await page.goto(`${BASE_URL}/login`, { waitUntil: "networkidle0" });
  await page.type("input[type=email], #email", email);
  await page.type("input[type=password]", made.temporaryPassword);
  await Promise.all([page.waitForNavigation({ waitUntil: "networkidle0" }), page.click("button[type=submit]")]);
  check("the one-time password must be changed first", page.url().includes("/change-password"), page.url());
  const before = await sessionCookie(page);
  await page.waitForSelector("#cur"); await sleep(800);
  await page.type("#cur", made.temporaryPassword);
  await page.type("#new", demoPassword());
  await page.type("#confirm", demoPassword());
  await page.$eval("#confirm", (e) => e.blur());
  await Promise.all([page.waitForNavigation({ waitUntil: "networkidle0", timeout: 20000 }).catch(() => {}),
    page.evaluate(() => [...document.querySelectorAll("button[type=submit]")].find((b) => b.textContent.includes("Update password")).click())]);
  await sleep(1500);
  check("after choosing a password the student home opens", page.url().endsWith("/student"), page.url());
  const after = await sessionCookie(page);
  check("the browser holds a new session cookie", !!before && !!after && before.value !== after.value);
  await page.goto(`${BASE_URL}/profile`, { waitUntil: "networkidle0" });
  check("the new cookie is signed in", !page.url().includes("/login"), page.url());

  // A copy of the old cookie in another profile: signed out.
  const other = await browser.createBrowserContext();
  await other.setCookie({ name: before.name, value: before.value, domain: before.domain, path: before.path, httpOnly: true });
  const stale = await other.newPage();
  await stale.goto(`${BASE_URL}/student`, { waitUntil: "networkidle0" });
  check("a copy of the old cookie is sent to the sign-in page", stale.url().includes("/login"), stale.url());
  check("no console errors", refused.length === 0, refused.slice(0, 3).join(" | "));
} finally {
  await browser.close();
  const gone = await fetch(`${API}/api/v1/students/${made.id}`, { method: "DELETE", headers });
  check("the student made for the check is deleted", gone.ok, String(gone.status));
}
const passed = results.filter(Boolean).length;
console.log(`${passed}/${results.length} passed`);
process.exit(passed === results.length ? 0 : 1);
