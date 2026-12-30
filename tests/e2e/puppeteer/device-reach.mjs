// People ▸ Notifications on devices (owner request 2026-12-30): the admin sees who receives notifications on a device.
//   1. The page is in the admin's People menu; it says how many people are reached, lists everyone with a status,
//      and explains what to tell someone who is not getting notifications. Desktop and phone width.
//   2. "Show" narrows the list to people who are not getting them.
//   3. A teacher cannot open the page; the API refuses a teacher and a student.
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/device-reach.mjs
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { BASE_URL, launch, newPage, signIn, users, viewports, screenshot, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
const axeSource = fs.readFileSync(path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../node_modules/axe-core/axe.min.js"), "utf8");
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };
async function status(email) {
  const l = await (await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email, password: demoPassword(), institutionCode: null, client: "e2e" }) })).json();
  const r = await fetch(`${API}/api/v1/notifications/reach`, { headers: { Authorization: `Bearer ${l.accessToken}` } });
  return { status: r.status, body: r.ok ? await r.json() : null };
}
const fromApi = await status(users.admin);
const browser = await launch();
const errors = [];
try {
  for (const [name, viewport] of [["desktop", viewports.desktop], ["mobile", viewports.mobile]]) {
    const { page, consoleErrors, failedRequests } = await newPage(browser, viewport);
    if (name === "desktop") await signIn(page, users.admin);
    await page.goto(`${BASE_URL}/admin/devices`, { waitUntil: "networkidle0" });
    await page.waitForSelector("#reach-table", { timeout: 20000 });
    const seen = await page.evaluate(() => ({
      heading: document.querySelector("#reach-summary h2").textContent.trim(),
      rows: document.querySelectorAll("#reach-table tbody tr").length,
      badges: [...new Set([...document.querySelectorAll("#reach-table tbody .badge")].map((b) => b.textContent.trim()))],
      how: !!document.querySelector("#reach-how"),
      text: document.querySelector("main").innerText,
      overflow: document.documentElement.scrollWidth > innerWidth + 1,
    }));
    check(`${name}: the page says how many people are reached`, seen.heading.startsWith(`${fromApi.body.reached} of ${fromApi.body.people} `), seen.heading);
    check(`${name}: everyone who can sign in is listed with a status`, seen.rows === fromApi.body.people && seen.badges.every((b) => ["On", "Not turned on", "Not yet", "Switched off"].includes(b)), `${seen.rows} rows, ${seen.badges.join(", ")}`);
    check(`${name}: it explains what to tell someone who is not getting them`, seen.how === fromApi.body.reached < fromApi.body.people);
    check(`${name}: no device address is on the page`, !/googleapis|push\.apple|mozilla\.com/.test(seen.text));
    check(`${name}: nothing runs off the side`, !seen.overflow);
    await page.evaluate(axeSource);
    const v = (await page.evaluate(() => window.axe.run(document, { runOnly: ["wcag2a", "wcag2aa", "wcag21aa"] }))).violations.filter((x) => ["serious", "critical"].includes(x.impact));
    check(`${name}: no serious accessibility findings`, v.length === 0, v.map((x) => `${x.id} ${x.nodes[0]?.target}`).join("; "));
    await screenshot(page, `device-reach-${name}`);
    if (name === "desktop") {
      check("desktop: the page is in the People menu", await page.evaluate(() => [...document.querySelectorAll('a[href="/admin/devices"]')].some((a) => a.textContent.includes("Notifications on devices"))));
      await page.select("#reach-summary select", "off");
      await sleep(600);
      const off = await page.evaluate(() => [...document.querySelectorAll("#reach-table tbody .badge")].map((b) => b.textContent.trim()));
      const expected = fromApi.body.items.filter((i) => !(i.devices > 0 && !i.switchedOff)).length;
      check("desktop: “Show” narrows the list to people not getting notifications", off.length === expected && !off.includes("On"), `${off.length} of ${expected}`);
    }
    errors.push(...consoleErrors.map((e) => `${name}: ${e}`), ...failedRequests.map((e) => `${name}: ${e}`));
    await page.close();
  }
  check("the API refuses a teacher", (await status(users.privateTeacher)).status === 403);
  check("the API refuses a student", (await status(users.student)).status === 403);
  const other = await launch();
  try {
    const { page } = await newPage(other, viewports.desktop);
    await signIn(page, users.privateTeacher);
    await page.goto(`${BASE_URL}/admin/devices`, { waitUntil: "networkidle0" });
    await sleep(800);
    check("a teacher cannot open the page", !(await page.$("#reach-table")) && !(await page.$("#reach-summary")), page.url());
  } finally { await other.close(); }
} finally { await browser.close(); }
console.log(errors.length ? `\nConsole errors / failed requests:\n  ${errors.join("\n  ")}` : "\nNo console errors or failed requests.");
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} checks passed.`);
process.exit(failed.length || errors.length ? 1 : 0);
