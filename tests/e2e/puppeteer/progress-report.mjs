// A monthly progress report as a page the family can read, print or save as a PDF (owner request 2026-12-29).
//   1. The teacher sends a prepared report with a remark and gets "Open to print".
//   2. The student finds it under My progress ▸ Monthly reports, opens it (phone and desktop) and can print it;
//      the print layout shows the report without the app's menus.
//   3. Another student and another teacher are told it does not exist.
// Reports are prepared by the month-end automation, so this check adds one draft for the demo student straight
// to the LOCAL test database with psql (PG_URL, default the temp cluster in the README). Never point it at live data.
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/progress-report.mjs
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { BASE_URL, launch, newPage, signIn, users, viewports, screenshot, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
const PG_URL = process.env.PG_URL ?? "postgresql://studentsync:testpw@localhost:25432/StudentSync";
const PSQL = process.env.PSQL ?? "/opt/homebrew/opt/postgresql@16/bin/psql";
if (!/@(localhost|127\.0\.0\.1)[:/]/.test(PG_URL)) throw new Error("PG_URL must be a local test database.");
const axeSource = fs.readFileSync(path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../node_modules/axe-core/axe.min.js"), "utf8");
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };
const login = async (email) => (await (await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email, password: demoPassword(), institutionCode: null, client: "e2e" }) })).json());

const fatima = await login(users.fatima), priya = await login(users.privateTeacher);
const uuid = (v) => { if (!/^[0-9a-f-]{36}$/i.test(v)) throw new Error("Unexpected id"); return v; };
const remark = `Fractions are secure now; keep practising word problems (${Date.now().toString(36)}).`;
const id = execFileSync(PSQL, [PG_URL, "-Atc", `
  delete from "ProgressReports" where "StudentId" = '${uuid(fatima.user.id)}' and "Month" = date '2022-05-01';
  insert into "ProgressReports" ("Id","StudentId","TeacherId","Month","ClassesAttended","ClassesMissed","HoursAttended","HoursLeft","AssignmentsGraded","AverageMarkPercent","Status","CreatedAtUtc","TenantId")
  select gen_random_uuid(), s."Id", '${uuid(priya.user.id)}', date '2022-05-01', 7, 1, 7, 12.5, 2, 84.5, 'Draft', now(), s."TenantId" from "Students" s where s."Id" = '${uuid(fatima.user.id)}'
  returning "Id";`]).toString().split("\n").find((l) => /^[0-9a-f-]{36}$/.test(l.trim()))?.trim();
if (!id) throw new Error("Could not add the test report.");

const browser = await launch();
const errors = [];
const open = async (email, viewport) => {
  const { page } = await newPage(browser, viewport);
  page.on("pageerror", (e) => errors.push(e.message));
  page.on("console", (m) => { if (m.type() === "error" && !/404|Failed to load resource/.test(m.text())) errors.push(m.text()); });
  await signIn(page, email);
  return page;
};
const axe = async (page, name) => {
  await page.evaluate(axeSource);
  const v = (await page.evaluate(() => window.axe.run(document, { runOnly: ["wcag2a", "wcag2aa", "wcag21aa"] }))).violations.filter((x) => ["serious", "critical"].includes(x.impact));
  check(`${name}: no serious accessibility findings`, v.length === 0, v.map((x) => `${x.id} ${x.nodes[0]?.target}`).join("; "));
};
try {
  // 1. The teacher sends it.
  const t = await open(users.privateTeacher, viewports.desktop);
  await t.goto(`${BASE_URL}/progress-reports`, { waitUntil: "networkidle0" });
  await t.waitForSelector(`#prr-${id}`);
  check("teacher: a report can be previewed before it is sent", !!(await t.$(`a.pr-preview[href="/progress/reports/${id}"]`)));
  await t.type(`#prr-${id}`, remark);
  await t.$eval(`#prr-${id}`, (e) => e.blur());
  await sleep(300);
  await t.evaluate((i) => document.getElementById(`prr-${i}`).closest(".pr-card").querySelector(".btn-primary").click(), id);
  await sleep(1500);
  // The list opens on "to send": switch it to Sent (buttons on desktop, a dropdown on phones).
  await t.evaluate(() => [...document.querySelectorAll(".pr-filter button, .pr-filter [role=radio], .pr-filter label")].find((b) => /^\s*sent/i.test(b.textContent))?.click());
  await t.waitForSelector(`a.pr-open[href="/progress/reports/${id}"]`, { timeout: 8000 }).catch(() => {});
  check("teacher: a sent report offers Open to print", !!(await t.$(`a.pr-open[href="/progress/reports/${id}"]`)));
  await t.goto(`${BASE_URL}/progress/reports/${id}`, { waitUntil: "networkidle0" });
  await t.waitForSelector(".doc");
  check("teacher: opens the report they sent", (await t.$eval(".doc", (d) => d.innerText)).includes(remark));
  await t.close();

  // 2. The student: phone first.
  const s = await open(users.fatima, viewports.mobile);
  await s.goto(`${BASE_URL}/progress`, { waitUntil: "networkidle0" });
  await s.waitForSelector(".report-list");
  const row = await s.$(`a.report-row[href="/progress/reports/${id}"]`);
  check("student: the report is listed under Monthly reports", !!row, row ? await s.evaluate((a) => a.innerText.replace(/\s+/g, " "), row) : "");
  await screenshot(s, "progress-reports-student-list-mobile");
  await axe(s, "My progress (phone)");
  await Promise.all([s.waitForSelector(".doc"), row.click()]);
  await sleep(400);
  const text = await s.$eval(".doc", (d) => d.innerText.replace(/\s+/g, " "));
  check("student: the report shows month, figures and the teacher's remark", /May 2022/.test(text) && /7 of 8/.test(text) && /84\.5%/.test(text) && text.includes(remark), text.slice(0, 140));
  check("student: Print or save as PDF is offered", await s.$$eval(".doc-actions button", (b) => b.some((x) => /Print or save as PDF/.test(x.textContent))));
  check("student (phone): the app bar names the page", (await s.$eval(".appbar-title", (e) => e.dataset.title)) === "Progress report");
  check("student (phone): nothing runs off the screen", await s.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1));
  await screenshot(s, "progress-report-mobile");
  await axe(s, "Progress report (phone)");
  await s.emulateMediaType("print");
  const print = await s.evaluate(() => { const shown = (q) => [...document.querySelectorAll(q)].some((e) => e.offsetParent !== null || e.getClientRects().length > 0);
    return { doc: shown(".doc"), actions: shown(".doc-actions"), tabbar: shown(".tabbar"), menu: shown(".sidebar, .side-menu, nav.menu") }; });
  check("print layout: the report without buttons or menus", print.doc && !print.actions && !print.tabbar && !print.menu, JSON.stringify(print));
  // Several pages: nothing fixed that would repeat over every page, and plain block layout for the document.
  const paged = await s.evaluate(() => ({ overlay: getComputedStyle(document.querySelector(".shell"), "::after").display, doc: getComputedStyle(document.querySelector(".doc")).display }));
  check("print layout: no overlay on each page, block layout", paged.overlay === "none" && paged.doc === "block", JSON.stringify(paged));
  await s.emulateMediaType(null);
  await s.setViewport(viewports.desktop);
  await s.reload({ waitUntil: "networkidle0" });
  await s.waitForSelector(".doc");
  await screenshot(s, "progress-report-desktop");
  await axe(s, "Progress report (desktop)");
  await s.goto(`${BASE_URL}/notifications`, { waitUntil: "networkidle0" });
  check("student: the notification opens the report", await s.evaluate((i) => !!document.querySelector(`a[href="/progress/reports/${i}"]`) || document.body.innerHTML.includes(`/progress/reports/${i}`), id));
  await s.close();

  // 3. Other people.
  for (const [who, email] of [["another student", users.student], ["another teacher", users.teacher]]) {
    const p = await open(email, viewports.desktop);
    await p.goto(`${BASE_URL}/progress/reports/${id}`, { waitUntil: "networkidle0" });
    await sleep(500);
    const body = await p.evaluate(() => document.body.innerText);
    check(`${who}: cannot open the report`, !body.includes(remark) && !(await p.$(".doc")), body.replace(/\s+/g, " ").slice(-90));
    await p.close();
  }
  check("no browser errors", errors.length === 0, errors.slice(0, 3).join(" | "));
} finally {
  await browser.close();
  execFileSync(PSQL, [PG_URL, "-Atc", `delete from "Notifications" where "DedupeKey" = 'progress:${id}'; delete from "ProgressReports" where "Id" = '${id}';`]);
}
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} checks passed`);
process.exit(failed.length ? 1 : 0);
