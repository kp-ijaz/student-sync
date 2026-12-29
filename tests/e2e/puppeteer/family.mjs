// Parents sign in (owner decision 2026-12-29): read-only, their own child only.
//   1. The admin admits a student with the parent's email: two one-time passwords, one after the other.
//   2. The teacher shares a class report with a chapter and a quick-check score.
//   3. The parent signs in with the one-time password, must choose their own, and lands on the family home (phone,
//      tablet, desktop): next classes, class report, chapters, hours and fees; no Join link; nothing else opens.
//   4. The parent rates the teacher and asks for a meeting; the admin answers at /admin/family; the parent sees it.
//   5. The admin sets a mentor and sees Chapters and the parent on the student's page; People ▸ Parents lists them.
//   6. The student rates on /my-teachers (phone). The enquiry form offers "Best time to call".
// Everything made here is removed at the end (the class is cancelled; the admitted student and both parents deleted).
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/family.mjs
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
    const t = await r.text(); let parsed = null; try { parsed = t ? JSON.parse(t) : null; } catch { parsed = t; } return { ok: r.ok, status: r.status, body: parsed }; };
  return { user: l.user, get: (p) => call("GET", p), post: (p, b) => call("POST", p, b ?? {}), put: (p, b) => call("PUT", p, b ?? {}), del: (p) => call("DELETE", p) };
}
const axe = async (page, name) => {
  await page.evaluate(axeSource);
  const v = (await page.evaluate(() => window.axe.run(document, { runOnly: ["wcag2a", "wcag2aa", "wcag21aa"] }))).violations.filter((x) => ["serious", "critical"].includes(x.impact));
  check(`${name}: no serious accessibility findings`, v.length === 0, v.map((x) => `${x.id} ${x.nodes[0]?.target}`).join("; "));
};
const noOverflow = (page) => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1);
const text = (page) => page.evaluate(() => document.body.innerText.replace(/\s+/g, " "));
const clickText = (page, selector, label) => page.evaluate((s, l) => { const b = [...document.querySelectorAll(s)].find((x) => x.innerText.trim().startsWith(l)); if (!b) return false; b.click(); return true; }, selector, label);
const setValue = (page, selector, value) => page.$eval(selector, (e, v) => { e.value = v; e.dispatchEvent(new Event("change", { bubbles: true })); }, value);
const uuid = (v) => { if (!/^[0-9a-f-]{36}$/i.test(v)) throw new Error("Unexpected id"); return v; };

const admin = await api(users.admin), fatima = await api(users.fatima);
const tag = Date.now().toString(36);
const covered = `Fractions on a number line, six examples (${tag}).`;
const parentEmail = `parent-${tag}@horizon.example.test`, admitParentEmail = `parent-admit-${tag}@horizon.example.test`;
const teacher = (await admin.get("teachers?pageSize=100")).body.items.find((t) => t.email === users.privateTeacher);
const subject = teacher.subjects[0];
const chapter = await admin.post(`academics/subjects/${subject.id}/chapters`, { title: `Fractions ${tag}`, order: 1 });
let sessionId = null, parentId = null, admittedStudentId = null, reportRow = null;
for (const hoursAgo of [3, 5, 7, 27, 29, 51]) {
  const start = new Date(Date.now() - hoursAgo * 3600000 + 4 * 3600000); // wall clock in the UAE (UTC+4, no DST)
  const made = await admin.post("sessions/batch", { items: [{ title: `${subject.name} · family check ${tag}`, sessionType: "OneToOne", teacherId: teacher.id, subjectId: subject.id,
    studentIds: [fatima.user.id], timeZoneId: "Asia/Dubai", localDate: start.toISOString().slice(0, 10), localStartTime: start.toISOString().slice(11, 14) + "00:00", durationMinutes: 30, deliveryMode: "Online" }] });
  if (made.ok) { sessionId = made.body.sessionIds[0]; break; }
}
if (!sessionId) throw new Error("Could not book a past class for the check.");

const browsers = [await launch(), await launch(), await launch(), await launch()];
const [adminBrowser, teacherBrowser, parentBrowser, studentBrowser] = browsers;
const errors = [];
const watch = async (browser, viewport) => {
  const { page } = await newPage(browser, viewport);
  page.on("pageerror", (e) => errors.push(e.message));
  page.on("console", (m) => { if (m.type() === "error" && !/40[34]|Failed to load resource/.test(m.text())) errors.push(m.text()); });
  return page;
};
const open = async (browser, email, viewport) => { const page = await watch(browser, viewport); await signIn(page, email); return page; };
try {
  // 1. Admission with a parent.
  const a = await open(adminBrowser, users.admin, viewports.desktop);
  await a.goto(`${BASE_URL}/admin/students/new`, { waitUntil: "networkidle0" });
  await a.waitForSelector("#an");
  await a.type("#an", `Family Check ${tag} (Demo Student)`);
  await a.type("#ae", `family-${tag}@horizon.example.test`);
  const grade = await a.$eval("#ag", (s) => [...s.options].find((o) => /7/.test(o.textContent))?.value ?? [...s.options].find((o) => o.value)?.value);
  await a.select("#ag", grade);
  await a.select("#asy", await a.$eval("#asy", (s) => ([...s.options].find((o) => /kerala/i.test(o.textContent)) ?? [...s.options].find((o) => o.value)).value));
  await a.waitForFunction(() => /Subjects in /.test(document.body.innerText), { timeout: 15000 });
  const ticked = () => [...document.querySelectorAll(".admit-subjects label input")].some((i) => i.checked);
  if (await a.$(".admit-subjects label input")) await a.$eval(".admit-subjects label input", (i) => { if (!i.checked) i.click(); });
  else { await a.type("#anew", "Maths"); await a.waitForFunction(() => [...document.querySelectorAll(".admit-add-subj button")].some((b) => !b.disabled)); await a.click(".admit-add-subj button"); }
  await a.waitForFunction(ticked, { timeout: 15000 });
  await a.$$eval("details.admit-optional", (ds) => ds.forEach((d) => { d.open = true; }));
  await a.type("#agn", "Fictional Parent");
  await a.type("#agp", "+971 50 222 0202");
  await a.type("#age", admitParentEmail);
  await a.$eval("#age", (e) => { e.blur(); e.scrollIntoView({ block: "center" }); });
  await sleep(400);
  await screenshot(a, "family-admission-parent-desktop");
  await clickText(a, "button", "Admit student");
  await a.waitForFunction(() => /Student account created/.test(document.body.innerText), { timeout: 20000 });
  const password = () => a.$eval(".modal .info-panel.num, dialog .info-panel.num, .info-panel.num", (e) => e.textContent.trim());
  const studentPassword = await password();
  await clickText(a, ".info-panel.num ~ .form-actions button", "Done");
  await a.waitForFunction(() => /Parent account created/.test(document.body.innerText), { timeout: 10000 }).catch(() => {});
  const second = await text(a);
  const admitParentPassword = /Parent account created/.test(second) ? await password() : null;
  check("admission: a second one-time password is shown for the parent", !!admitParentPassword && admitParentPassword !== studentPassword && second.includes("Fictional Parent"));
  await screenshot(a, "family-admission-parent-password-desktop");
  await Promise.all([a.waitForNavigation({ waitUntil: "networkidle0" }), clickText(a, ".info-panel.num ~ .form-actions button", "Done")]);
  admittedStudentId = a.url().match(/students\/([0-9a-f-]{36})/)?.[1] ?? null;
  check("admission: opens the new student's page afterwards", !!admittedStudentId);
  await a.waitForSelector("#parents", { timeout: 10000 }).catch(() => {});
  await sleep(600);
  check("student page: the parent is listed under Parents who can sign in", ((await a.$eval("#parents", (e) => e.innerText).catch(() => "")) ?? "").includes(admitParentEmail));

  // The demo student's parent, made through the API (the same call the page makes).
  const made = await admin.post("parents", { fullName: `Check Parent ${tag}`, email: parentEmail, studentId: fatima.user.id, relationship: "Mother" });
  if (!made.ok) throw new Error(`Could not create the parent: ${made.status}`);
  parentId = made.body.id;

  // 2. The teacher's class report with chapter and quick check.
  const t = await open(teacherBrowser, users.privateTeacher, viewports.desktop);
  await t.goto(`${BASE_URL}/sessions/${sessionId}?tab=report`, { waitUntil: "networkidle0" });
  await t.waitForSelector("#cr-covered");
  await t.type("#cr-covered", covered);
  check("teacher: the class's chapters are offered", await t.$eval("#cr-chapter", (s, id) => [...s.options].some((o) => o.value === id), chapter.body.id));
  await t.select("#cr-chapter", chapter.body.id);
  await t.type("#cr-qs", "4");
  await t.$eval("#cr-qs", (e) => e.blur());
  await sleep(300);
  await clickText(t, ".report-tab .form-actions button", "Share with student");
  await sleep(900);
  check("teacher: one number alone is refused", /Enter both numbers/.test(await text(t)));
  await t.type("#cr-qo", "5");
  await t.$eval("#cr-qo", (e) => e.blur());
  await sleep(300);
  await clickText(t, ".report-tab .form-actions button", "Share with student");
  await t.waitForFunction(() => document.querySelector(".report-tab [role=status]")?.textContent.trim() === "Shared", { timeout: 10000 }).catch(() => {});
  check("teacher: shared with chapter and quick check", (await t.$eval(".report-tab [role=status]", (e) => e.textContent.trim()).catch(() => "")) === "Shared");
  await screenshot(t, "family-class-report-teacher-desktop");
  await axe(t, "Class report with chapter and quick check (desktop)");
  await t.setViewport(viewports.mobile);
  await t.reload({ waitUntil: "networkidle0" });
  await t.waitForSelector("#cr-covered");
  check("teacher (phone): nothing runs off the screen", await noOverflow(t));
  await screenshot(t, "family-class-report-teacher-mobile");

  // 3. The parent's first sign-in.
  const p = await watch(parentBrowser, viewports.mobile);
  await p.goto(`${BASE_URL}/login`, { waitUntil: "networkidle0" });
  await p.type("input[type=email], #email", parentEmail);
  await p.type("input[type=password]", made.body.temporaryPassword);
  await Promise.all([p.waitForNavigation({ waitUntil: "networkidle0" }), p.click("button[type=submit]")]);
  check("parent: the one-time password must be changed first", p.url().includes("/change-password"), p.url());
  await p.waitForSelector("#cur"); await sleep(800);
  await p.type("#cur", made.body.temporaryPassword);
  await p.type("#new", demoPassword());
  await p.type("#confirm", demoPassword());
  await p.$eval("#confirm", (e) => e.blur());
  await Promise.all([p.waitForNavigation({ waitUntil: "networkidle0", timeout: 15000 }).catch(() => {}), clickText(p, "button[type=submit]", "Update password")]);
  check("parent: after choosing a password, the family home opens", p.url().endsWith("/parent"), p.url());
  if (!p.url().endsWith("/parent")) await p.goto(`${BASE_URL}/parent`, { waitUntil: "networkidle0" });
  await p.waitForSelector("#child-h", { timeout: 10000 });
  await sleep(800);
  const home = await text(p);
  check("parent home: the child's name", (await p.$eval("#child-h", (e) => e.textContent)).includes(fatima.user.fullName ?? "Fatima"));
  check("parent home: the class report with its chapter and quick check", home.includes(covered) && home.includes(`Fractions ${tag}`) && /4\s*(of|out of|\/)\s*5/.test(home));
  check("parent home: hours and fees, attendance", home.includes("Hours and fees") && home.includes("Attendance"));
  check("parent home: no Join button or class link", !(await p.evaluate(() => [...document.querySelectorAll("main a, main button")].some((x) => /^join/i.test(x.innerText.trim()) || /meet\.google|zoom\.us/.test(x.href ?? "")))));
  for (const [size, viewport] of Object.entries(viewports)) {
    await p.setViewport(viewport); await sleep(500);
    check(`parent home (${size}): nothing runs off the screen`, await noOverflow(p));
    await screenshot(p, `family-parent-home-${size}`);
    await axe(p, `Parent home (${size})`);
  }
  await p.setViewport(viewports.mobile);
  const tabs = await p.$$eval(".bottom-nav a, .tabbar a, nav[aria-label='Main tabs'] a", (as) => as.map((x) => x.innerText.trim()).filter(Boolean));
  check("parent (phone): four tabs: Home, News, Alerts, Profile", ["Home", "News", "Alerts", "Profile"].every((n) => tabs.some((x) => x.includes(n))), tabs.join(","));

  // Nothing else opens.
  for (const address of ["/sessions", "/admin/students", `/students/${fatima.user.id}`, "/messages", "/play", "/doubts", "/admin/family"]) {
    await p.goto(`${BASE_URL}${address}`, { waitUntil: "networkidle0" });
    await sleep(300);
    const body = await text(p);
    const refused = !p.url().endsWith(address) || /not allowed|don.t have access|no access|permission|not found|can.t open/i.test(body);
    check(`parent: ${address} does not open`, refused && !/Add student|Mark attendance/.test(body), `${p.url().replace(BASE_URL, "")} ${body.slice(0, 60)}`);
  }

  // 4. Rating and a meeting request.
  await p.goto(`${BASE_URL}/parent`, { waitUntil: "networkidle0" });
  await p.waitForSelector("#ft-h", { timeout: 10000 });
  await p.$eval("#ft-h", (e) => e.scrollIntoView({ block: "start" }));
  await clickText(p, ".family-teacher-list button", "Rate");
  await p.waitForSelector(".rating .rating-star");
  await p.evaluate(() => document.querySelectorAll(".rating .rating-star")[4].click());
  await p.type("#ft-c", `Explains patiently (${tag}).`);
  await p.$eval("#ft-c", (e) => e.blur());
  await sleep(300);
  await screenshot(p, "family-rate-teacher-mobile");
  await axe(p, "Rate a teacher (phone)");
  await clickText(p, "button", "Save rating");
  await p.waitForFunction(() => !!document.querySelector("[aria-label='You rated 5 of 5 this month']"), { timeout: 10000 }).catch(() => {});
  check("parent: the rating is saved and shown", !!(await p.$("[aria-label='You rated 5 of 5 this month']")));
  await clickText(p, ".family-teacher-list button", "Ask to meet");
  await p.waitForSelector("#ft-n");
  await p.type("#ft-n", `Talk about exam preparation (${tag}).`);
  await p.type("#ft-t", "Weekdays after 6 pm");
  await p.$eval("#ft-t", (e) => e.blur());
  await sleep(300);
  await clickText(p, "button", "Send to the centre");
  await p.waitForFunction((x) => document.body.innerText.includes("What you asked the centre") && document.body.innerText.includes(x), { timeout: 10000 }, `(${tag})`).catch(() => {});
  check("parent: the meeting request is listed as waiting", /What you asked the centre/.test(await text(p)));
  check("parent (phone): nothing runs off the screen with requests", await noOverflow(p));
  await p.$eval("#ft-h", (e) => e.scrollIntoView({ block: "start" }));
  await screenshot(p, "family-parent-teachers-mobile");

  // The admin answers.
  await a.goto(`${BASE_URL}/admin/family`, { waitUntil: "networkidle0" });
  await a.waitForFunction((x) => document.body.innerText.includes(x), { timeout: 10000 }, `(${tag})`).catch(() => {});
  check("admin: the request is on the family desk", (await text(a)).includes(`Talk about exam preparation (${tag}).`));
  await screenshot(a, "family-desk-desktop");
  await axe(a, "Family requests (desktop)");
  await a.evaluate((x) => [...document.querySelectorAll("li, tr, article, .card")].filter((r) => r.innerText.includes(x)).pop().querySelector("button").click(), `(${tag})`);
  await a.waitForSelector("#fd-a");
  const day = new Date(Date.now() + 3 * 86400000).toISOString().slice(0, 10);
  if (!(await a.$("#fd-d"))) { await clickText(a, ".choice-pills .pick", "Agree"); await a.waitForSelector("#fd-d", { timeout: 4000 }).catch(() => {}); }
  await setValue(a, "#fd-d", day);
  await setValue(a, "#fd-t", "18:30");
  await a.type("#fd-a", `See you then (${tag}).`);
  await a.$eval("#fd-a", (e) => e.blur());
  await sleep(300);
  await screenshot(a, "family-desk-answer-desktop");
  await clickText(a, "button", "Send answer");
  await sleep(1200);
  await a.setViewport(viewports.mobile);
  await a.goto(`${BASE_URL}/admin/family`, { waitUntil: "networkidle0" });
  await sleep(600);
  check("admin (phone): the family desk fits", await noOverflow(a));
  await screenshot(a, "family-desk-mobile");
  await clickText(a, "[role=tab]", "Teacher ratings");
  await sleep(900);
  check("admin: the rating and its comment are shown", (await text(a)).includes(`Explains patiently (${tag}).`));
  await screenshot(a, "family-desk-ratings-mobile");
  await axe(a, "Teacher ratings (phone)");
  await a.setViewport(viewports.desktop);

  await p.goto(`${BASE_URL}/parent`, { waitUntil: "networkidle0" });
  await p.waitForSelector("#ft-h", { timeout: 10000 });
  await sleep(600);
  const answered = await text(p);
  check("parent: sees the centre's answer and the meeting time", answered.includes(`See you then (${tag}).`) && /Accepted|Agreed/.test(answered), answered.match(/What you asked the centre.{0,200}/)?.[0] ?? "");
  await p.goto(`${BASE_URL}/notifications`, { waitUntil: "networkidle0" });
  await sleep(500);
  const links = await p.$$eval("main a[href]", (as) => as.map((x) => x.getAttribute("href")));
  check("parent: every notification opens a page a parent has", links.filter((h) => h.startsWith("/")).every((h) => /^\/(parent|progress\/reports\/|announcements|notifications|profile)/.test(h)), links.join(" "));
  await screenshot(p, "family-parent-notifications-mobile");

  // The monthly report, opened by the parent.
  const month = new Date().toISOString().slice(0, 7) + "-01";
  if (execFileSync(PSQL, [PG_URL, "-Atc", `select count(*) from "ProgressReports" where "StudentId" = '${uuid(fatima.user.id)}' and "Month" = date '${month}'`]).toString().trim() === "0") {
    reportRow = execFileSync(PSQL, [PG_URL, "-Atc", `insert into "ProgressReports" ("Id","StudentId","TeacherId","Month","ClassesAttended","ClassesMissed","HoursAttended","AssignmentsGraded","Status","SentAtUtc","CreatedAtUtc","TenantId")
      select gen_random_uuid(), s."Id", '${uuid(teacher.id)}', date '${month}', 4, 0, 4, 0, 'Sent', now(), now(), s."TenantId" from "Students" s where s."Id" = '${uuid(fatima.user.id)}' returning "Id";`])
      .toString().split("\n").find((l) => /^[0-9a-f-]{36}$/.test(l.trim()))?.trim();
    await p.goto(`${BASE_URL}/parent`, { waitUntil: "networkidle0" });
    await p.waitForSelector("#month-h");
    const link = await p.$eval(`a[href='/progress/reports/${reportRow}']`, (x) => x.getAttribute("href")).catch(() => null);
    check("parent home: the monthly report is listed", !!link);
    await p.goto(`${BASE_URL}/progress/reports/${reportRow}`, { waitUntil: "networkidle0" });
    await p.waitForSelector(".doc", { timeout: 10000 }).catch(() => {});
    check("parent: the monthly report opens", !!(await p.$(".doc")));
    check("parent (phone): the report fits", await noOverflow(p));
    await screenshot(p, "family-parent-monthly-report-mobile");
  } else console.log("SKIP  monthly report: the demo student already has a report for this month");

  // 5. Mentor, chapters and the parents list.
  await a.goto(`${BASE_URL}/students/${fatima.user.id}`, { waitUntil: "networkidle0" });
  await a.waitForSelector("#sp-mentor", { timeout: 10000 });
  await a.select("#sp-mentor", teacher.id);
  await sleep(1200);
  const profile = await text(a);
  check("student page: Chapters shows the chapter covered", profile.includes(`Fractions ${tag}`));
  check("student page: the parent who can sign in is listed", profile.includes(parentEmail));
  await a.$eval("#parents", (e) => e.scrollIntoView({ block: "center" }));
  await screenshot(a, "family-student-profile-desktop");
  check("admin: the mentor is saved", JSON.stringify((await admin.get(`students/${fatima.user.id}`)).body).includes(`"mentorTeacherId":"${teacher.id}"`));
  await a.goto(`${BASE_URL}/admin/parents`, { waitUntil: "networkidle0" });
  await a.waitForFunction((x) => document.body.innerText.includes(x), { timeout: 10000 }, parentEmail).catch(() => {});
  check("admin: People ▸ Parents lists the account with its child", (await text(a)).includes(parentEmail));
  await screenshot(a, "family-parents-desktop");
  await axe(a, "Parents (desktop)");
  await clickText(a, "#parents .card-head button", "Add a parent");
  await sleep(500);
  await screenshot(a, "family-parents-add-desktop");
  await axe(a, "Add a parent dialog (desktop)");
  await a.keyboard.press("Escape");
  await a.setViewport(viewports.mobile);
  await a.reload({ waitUntil: "networkidle0" });
  await sleep(600);
  check("admin (phone): Parents fits", await noOverflow(a));
  await screenshot(a, "family-parents-mobile");
  await p.goto(`${BASE_URL}/parent`, { waitUntil: "networkidle0" });
  await p.waitForSelector("#child-h");
  check("parent home: the mentor is named", (await text(p)).includes(`Mentor: ${teacher.fullName ?? teacher.name}`), (await p.$eval(".family-child", (e) => e.innerText)));

  // 6. The student's own page, and the enquiry form.
  const s = await open(studentBrowser, users.fatima, viewports.mobile);
  await s.goto(`${BASE_URL}/my-teachers`, { waitUntil: "networkidle0" });
  await s.waitForSelector("#ft-h", { timeout: 10000 });
  await sleep(500);
  const mine = await text(s);
  check("student: My teachers lists the teacher, with rate and another-teacher but no meeting", mine.includes(teacher.fullName ?? teacher.name) && /Rate/.test(mine) && !/Ask to meet/.test(mine));
  check("student (phone): nothing runs off the screen", await noOverflow(s));
  await screenshot(s, "family-my-teachers-mobile");
  await axe(s, "My teachers (phone)");
  await s.goto(`${BASE_URL}/progress`, { waitUntil: "networkidle0" });
  await sleep(800);
  check("student: Progress shows chapters", (await text(s)).includes(`Fractions ${tag}`));
  await screenshot(s, "family-student-progress-mobile");

  const form = (await admin.get("marketing/enquiry-form")).body;
  if (form && !form.enabled) await admin.put("marketing/enquiry-form", { enabled: true });
  if (form?.code) {
    const v = await watch(studentBrowser, viewports.mobile);
    await v.goto(`${BASE_URL}/enquire/${form.code}`, { waitUntil: "networkidle0" });
    check("enquiry form: Best time to call is offered", await v.$eval("select[name=preferredTime]", (x) => [...x.options].map((o) => o.textContent.trim()).join(",")).then((o) => /Morning/.test(o) && /Weekend/.test(o)).catch(() => false));
    check("enquiry form (phone): fits", await noOverflow(v));
    await screenshot(v, "family-enquiry-form-mobile");
    await axe(v, "Enquiry form (phone)");
    if (!form.enabled) await admin.put("marketing/enquiry-form", { enabled: false });
  } else console.log("SKIP  enquiry form: no form in this database");

  await p.goto(`${BASE_URL}/`, { waitUntil: "networkidle0" });
  await p.waitForFunction(() => location.pathname === "/parent", { timeout: 8000 }).catch(() => {});
  check("parent: the app's front door leads to the family home", p.url().endsWith("/parent"), p.url());
  for (const address of ["/profile", "/announcements", "/notifications"]) {
    await p.goto(`${BASE_URL}${address}`, { waitUntil: "networkidle0" });
    check(`parent: ${address} opens`, p.url().endsWith(address) && !/don.t have access/i.test(await text(p)), p.url());
  }
  // Switched off: the parent's next page asks them to sign in again or refuses.
  await admin.put(`parents/${parentId}`, { fullName: `Check Parent ${tag}`, isActive: false });
  const off = await (await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email: parentEmail, password: demoPassword(), institutionCode: null, client: "e2e" }) }));
  check("parent: a switched-off account cannot sign in", off.status === 401 || off.status === 403, String(off.status));
  check("no browser errors", errors.length === 0, errors.slice(0, 3).join(" | "));
} finally {
  for (const b of browsers) await b.close();
  if (reportRow) execFileSync(PSQL, [PG_URL, "-Atc", `delete from "ProgressReports" where "Id" = '${reportRow}';`]);
  await admin.put(`students/${fatima.user.id}/mentor`, { teacherId: null });
  await admin.post(`sessions/${sessionId}/cancel`, { reason: "Browser check finished" });
  if (admittedStudentId) {
    for (const x of (await admin.get(`students/${admittedStudentId}/parents`)).body ?? []) await admin.del(`parents/${x.id}`);
    await admin.del(`students/${admittedStudentId}`);
  }
  // Leave nothing behind for the demo student: what the check wrote about the test class and its people.
  execFileSync(PSQL, [PG_URL, "-Atc", `delete from "Notifications" where "Link" = '/sessions/${uuid(sessionId)}?tab=report' or "Body" like '%(${tag})%' or "Title" like '%(${tag})%';
    delete from "TeacherFeedback" where "Comment" like '%(${tag})%'; delete from "FamilyRequests" where "Note" like '%(${tag})%';
    delete from "ClassReports" where "SessionId" = '${uuid(sessionId)}'; delete from "Chapters" where "Id" = '${uuid(chapter.body.id)}';`]);
  // Last: with the rating and request gone, the parent is deleted for good (not just switched off).
  if (parentId) await admin.del(`parents/${parentId}`);
}
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} checks passed`);
process.exit(failed.length ? 1 : 0);
