// The teacher's report after a class (CLAUDE.md addendum F): what was covered, how it went, homework, what comes next.
//   1. The teacher writes it on the class page (Class report tab) and saves a draft: the student sees nothing yet.
//   2. The teacher shares it: the student's class page shows it (phone), and the notification opens it.
//   3. The student's monthly progress report lists it under "What we covered".
//   4. The teacher stops sharing: it leaves the student's page.
// Books one past class for the demo teacher and student through the API and cancels it at the end. The monthly report
// row is added to (and removed from) the LOCAL test database with psql, as in progress-report.mjs.
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/class-report.mjs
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
async function api(email) {
  const l = await (await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email, password: demoPassword(), institutionCode: null, client: "e2e" }) })).json();
  const headers = { Authorization: `Bearer ${l.accessToken}`, "Content-Type": "application/json" };
  const call = async (method, p, body) => { const r = await fetch(`${API}/api/v1/${p}`, { method, headers, body: body ? JSON.stringify(body) : undefined });
    const t = await r.text(); return { ok: r.ok, status: r.status, body: t ? JSON.parse(t) : null }; };
  return { user: l.user, get: (p) => call("GET", p), post: (p, b) => call("POST", p, b ?? {}) };
}
const axe = async (page, name) => {
  await page.evaluate(axeSource);
  const v = (await page.evaluate(() => window.axe.run(document, { runOnly: ["wcag2a", "wcag2aa", "wcag21aa"] }))).violations.filter((x) => ["serious", "critical"].includes(x.impact));
  check(`${name}: no serious accessibility findings`, v.length === 0, v.map((x) => `${x.id} ${x.nodes[0]?.target}`).join("; "));
};
const noOverflow = (page) => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1);

const admin = await api(users.admin), fatima = await api(users.fatima);
const tag = Date.now().toString(36);
const covered = `Balancing chemical equations: five worked examples (${tag}).`;
const homework = `Worksheet 2, questions 1 to 6 (${tag}).`;
const teacher = (await admin.get("teachers?pageSize=100")).body.items.find((t) => t.email === users.privateTeacher);
let sessionId = null, reportRow = null, classDay = null;
for (const hoursAgo of [3, 5, 7, 27, 29, 51]) {
  const start = new Date(Date.now() - hoursAgo * 3600000 + 4 * 3600000); // wall clock in the UAE (UTC+4, no DST)
  const made = await admin.post("sessions/batch", { items: [{ title: `Chemistry · class report ${tag}`, sessionType: "OneToOne", teacherId: teacher.id, subjectId: teacher.subjects[0].id,
    studentIds: [fatima.user.id], timeZoneId: "Asia/Dubai", localDate: start.toISOString().slice(0, 10), localStartTime: start.toISOString().slice(11, 14) + "00:00", durationMinutes: 30, deliveryMode: "Online" }] });
  if (made.ok) { sessionId = made.body.sessionIds[0]; classDay = start.toISOString().slice(0, 10); break; }
}
if (!sessionId) throw new Error("Could not book a past class for the check.");

const teacherBrowser = await launch(), studentBrowser = await launch();
const errors = [];
const open = async (browser, email, viewport) => {
  const { page } = await newPage(browser, viewport);
  page.on("pageerror", (e) => errors.push(e.message));
  page.on("console", (m) => { if (m.type() === "error" && !/404|Failed to load resource/.test(m.text())) errors.push(m.text()); });
  await signIn(page, email);
  return page;
};
const badge = (page) => page.$eval(".report-tab [role=status]", (e) => e.textContent.trim()).catch(() => null);
const studentReport = async (page) => { await page.goto(`${BASE_URL}/sessions/${sessionId}?tab=report`, { waitUntil: "networkidle0" }); await sleep(700);
  return page.$eval("#report", (e) => e.innerText.replace(/\s+/g, " ")).catch(() => null); };
try {
  // 1. The teacher writes a draft.
  const t = await open(teacherBrowser, users.privateTeacher, viewports.desktop);
  await t.goto(`${BASE_URL}/sessions/${sessionId}`, { waitUntil: "networkidle0" });
  await t.evaluate(() => [...document.querySelectorAll('[role=tab]')].find((b) => b.textContent.trim() === "Class report").click());
  await t.waitForSelector("#cr-covered");
  check("teacher: the Class report tab opens an empty report", (await badge(t)) === "Not written yet");
  await t.type("#cr-covered", covered);
  await t.type("#cr-homework", homework);
  await t.evaluate(() => [...document.querySelectorAll(".report-tab .choice-pills .pick")].find((b) => b.textContent.trim() === "Getting there").click());
  await t.$eval("#cr-homework", (e) => e.blur());
  await sleep(300);
  // Press a button of the form and wait for the status badge to say what is expected (no fixed waits).
  const press = async (label, expect) => {
    await t.evaluate((l) => [...document.querySelectorAll(".report-tab .form-actions button")].find((b) => b.textContent.trim().startsWith(l)).click(), label);
    await t.waitForFunction((e) => document.querySelector(".report-tab [role=status]")?.textContent.trim() === e, { timeout: 10000 }, expect).catch(() => {});
  };
  // The one required answer is asked for in the form's words, and nothing typed is lost.
  await t.$eval("#cr-covered", (e) => { e.value = ""; e.dispatchEvent(new Event("change", { bubbles: true })); });
  await press("Share with student", "never");
  check("teacher: an empty report is refused in the form, keeping what was typed", !!(await t.$("#cr-covered-err")) && (await t.$eval("#cr-homework", (e) => e.value)) === homework && (await badge(t)) === "Not written yet");
  await t.type("#cr-covered", covered);
  await t.$eval("#cr-covered", (e) => e.blur());
  await sleep(300);
  await press("Save draft", "Draft");
  check("teacher: saved as a draft", (await badge(t)) === "Draft");
  const s = await open(studentBrowser, users.fatima, viewports.mobile);
  check("student: a draft is not shown", (await studentReport(s)) === null);

  // 2. Shared.
  await press("Share with student", "Shared");
  check("teacher: shared", (await badge(t)) === "Shared");
  await screenshot(t, "class-report-teacher-desktop");
  await axe(t, "Class report tab (desktop)");
  const shown = await studentReport(s);
  check("student: the shared report shows what was covered, how it went and the homework", !!shown && shown.includes(covered) && shown.includes("Getting there") && shown.includes(homework), (shown ?? "").slice(0, 120));
  check("student (phone): nothing runs off the screen", await noOverflow(s));
  await s.$eval("#report", (e) => e.scrollIntoView({ block: "start" }));
  await screenshot(s, "class-report-student-mobile");
  await axe(s, "Class page with report (phone)");
  await s.goto(`${BASE_URL}/notifications`, { waitUntil: "networkidle0" });
  await s.goto(`${BASE_URL}/student`, { waitUntil: "networkidle0" });
  await s.waitForSelector(".home-homework", { timeout: 8000 }).catch(() => {});
  check("student home: Homework from your last class", ((await s.$eval(".home-homework", (e) => e.innerText).catch(() => "")) ?? "").includes(homework));
  await screenshot(s, "student-home-homework-mobile");
  await s.goto(`${BASE_URL}/notifications`, { waitUntil: "networkidle0" });
  check("student: the notification leads with the homework", (await s.evaluate(() => document.body.innerText)).includes(`Homework: ${homework}`.slice(0, 60)));
  check("student: the notification opens the class report", await s.evaluate((i) => document.body.innerHTML.includes(`/sessions/${i}?tab=report`), sessionId));

  // The teacher's form on a phone: a dropdown instead of the row of buttons.
  await t.setViewport(viewports.mobile);
  await t.goto(`${BASE_URL}/sessions/${sessionId}?tab=report`, { waitUntil: "networkidle0" });
  await t.waitForSelector("#cr-covered");
  check("teacher (phone): the saved answers are back, in a dropdown", (await t.$eval("#cr-covered", (e) => e.value)) === covered
    && await t.$eval(".report-tab .choice-select", (e) => getComputedStyle(e).display !== "none" && e.selectedOptions[0].textContent.trim() === "Getting there"));
  check("teacher (phone): nothing runs off the screen", await noOverflow(t));
  await screenshot(t, "class-report-teacher-mobile");
  await axe(t, "Class report tab (phone)");

  // 3. The monthly progress report lists it.
  const uuid = (v) => { if (!/^[0-9a-f-]{36}$/i.test(v)) throw new Error("Unexpected id"); return v; };
  const month = classDay.slice(0, 7) + "-01"; // the month the class is in, which near a month's start is not this month
  const before = execFileSync(PSQL, [PG_URL, "-Atc", `select count(*) from "ProgressReports" where "StudentId" = '${uuid(fatima.user.id)}' and "Month" = date '${month}'`]).toString().trim();
  if (before === "0") {
    reportRow = execFileSync(PSQL, [PG_URL, "-Atc", `insert into "ProgressReports" ("Id","StudentId","TeacherId","Month","ClassesAttended","ClassesMissed","HoursAttended","AssignmentsGraded","Status","SentAtUtc","CreatedAtUtc","TenantId")
      select gen_random_uuid(), s."Id", '${uuid(teacher.id)}', date '${month}', 4, 0, 4, 0, 'Sent', now(), now(), s."TenantId" from "Students" s where s."Id" = '${uuid(fatima.user.id)}' returning "Id";`])
      .toString().split("\n").find((l) => /^[0-9a-f-]{36}$/.test(l.trim()))?.trim();
    await s.goto(`${BASE_URL}/progress/reports/${reportRow}`, { waitUntil: "networkidle0" });
    await s.waitForSelector(".doc");
    const doc = await s.$eval(".doc", (d) => d.innerText.replace(/\s+/g, " "));
    check("monthly report: What we covered lists the class", doc.includes("What we covered") && doc.includes(covered) && doc.includes(homework), doc.slice(0, 100));
    check("monthly report (phone): nothing runs off the screen", await noOverflow(s));
    await screenshot(s, "progress-report-covered-mobile");
  } else console.log("SKIP  monthly report: the demo student already has a report for this month");

  // 4. Sharing stopped.
  await press("Stop sharing", "Draft");
  check("teacher: sharing stopped, kept as a draft", (await badge(t)) === "Draft");
  check("student: the report is gone again", (await studentReport(s)) === null);
  check("no browser errors", errors.length === 0, errors.slice(0, 3).join(" | "));
} finally {
  await teacherBrowser.close(); await studentBrowser.close();
  if (reportRow) execFileSync(PSQL, [PG_URL, "-Atc", `delete from "ProgressReports" where "Id" = '${reportRow}';`]);
  await admin.post(`sessions/${sessionId}/cancel`, { reason: "Browser check finished" });
  // Leave nothing behind for the demo student: the report and its notification go with the cancelled test class.
  if (/^[0-9a-f-]{36}$/i.test(sessionId)) execFileSync(PSQL, [PG_URL, "-Atc", `delete from "Notifications" where "Link" = '/sessions/${sessionId}?tab=report'; delete from "ClassReports" where "SessionId" = '${sessionId}';`]);
}
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} checks passed`);
process.exit(failed.length ? 1 : 0);
