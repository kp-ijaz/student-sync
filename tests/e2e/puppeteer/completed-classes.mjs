// A student's completed classes in one list (/completed-classes): finished classes latest first, each saying what was
// covered and the homework (from the shared class report) and linking to what it holds (report, notes, files).
//   1. A past class is booked through the API; its teacher shares a class report and publishes a note.
//   2. The student finds the page from the side menu and the home's "Go to", sees the class with its report and note,
//      narrows the list by a word and by subject, sees the "no match" state, and opens the notes from the row.
//   3. Phone and tablet: nothing runs off the screen, no serious accessibility findings.
//   4. A teacher is refused the page.
// The class is cancelled at the end (a cancelled class leaves the list). Needs the API and web running with the demo data.
// Run: node puppeteer/completed-classes.mjs   (BASE_URL / API_BASE_URL point at another stack)
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { BASE_URL, launch, newPage, signIn, users, viewports, screenshot, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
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
  return { user: l.user, get: (p) => call("GET", p), post: (p, b) => call("POST", p, b ?? {}), put: (p, b) => call("PUT", p, b) };
}
const axe = async (page, name) => {
  await page.evaluate(axeSource);
  const v = (await page.evaluate(() => window.axe.run(document, { runOnly: ["wcag2a", "wcag2aa", "wcag21aa"] }))).violations.filter((x) => ["serious", "critical"].includes(x.impact));
  check(`${name}: no serious accessibility findings`, v.length === 0, v.map((x) => `${x.id} ${x.nodes[0]?.target}`).join("; "));
};
const noOverflow = (page) => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1);

const admin = await api(users.admin), fatima = await api(users.fatima), priya = await api(users.privateTeacher);
const tag = Date.now().toString(36);
const title = `Chemistry · completed ${tag}`;
const covered = `Naming ionic compounds, with six examples (${tag}).`;
const homework = `Workbook page 14 (${tag}).`;
const noteTitle = `Ion charges to remember ${tag}`;
const teacher = (await admin.get("teachers?pageSize=100")).body.items.find((t) => t.email === users.privateTeacher);
let sessionId = null;
for (const hoursAgo of [3, 5, 7, 27, 29, 51]) {
  const start = new Date(Date.now() - hoursAgo * 3600000 + 4 * 3600000); // wall clock in the UAE (UTC+4, no DST)
  const made = await admin.post("sessions/batch", { items: [{ title, sessionType: "OneToOne", teacherId: teacher.id, subjectId: teacher.subjects[0].id,
    studentIds: [fatima.user.id], timeZoneId: "Asia/Dubai", localDate: start.toISOString().slice(0, 10), localStartTime: start.toISOString().slice(11, 14) + "00:00", durationMinutes: 30, deliveryMode: "Online" }] });
  if (made.ok) { sessionId = made.body.sessionIds[0]; break; }
}
if (!sessionId) throw new Error("Could not book a past class for the check.");

const browser = await launch();
const errors = [];
const open = async (email, viewport) => {
  const { page } = await newPage(browser, viewport);
  page.on("pageerror", (e) => errors.push(e.message));
  page.on("console", (m) => { if (m.type() === "error" && !/Failed to load resource/.test(m.text())) errors.push(m.text()); });
  await signIn(page, email);
  return page;
};
const row = (page) => page.evaluate((t) => [...document.querySelectorAll(".cc-row")].find((r) => r.innerText.includes(t))?.innerText.replace(/\s+/g, " ") ?? null, title);
const rows = (page) => page.$$eval(".cc-row", (r) => r.length);
const list = async (page) => { await page.goto(`${BASE_URL}/completed-classes`, { waitUntil: "networkidle0" }); await page.waitForSelector(".cc-row, .state-view, .state", { timeout: 10000 }).catch(() => {}); await sleep(300); };
const type = async (page, text) => {
  await page.$eval("#cc-search", (e) => { e.value = ""; });
  await page.type("#cc-search", text);
  await page.keyboard.press("Enter");
  await sleep(1200);
};
try {
  const s = await open(users.fatima, viewports.desktop);

  // The way in: the side menu and the home's "Go to".
  check("home: Go to has Completed classes", await s.$$eval(".go-tile", (a) => a.some((x) => x.getAttribute("href") === "/completed-classes" && x.innerText.includes("Completed classes"))));
  check("side menu: Completed classes", await s.$$eval("nav a", (a) => a.some((x) => x.getAttribute("href") === "/completed-classes")));

  // Before anything is shared: the class is listed, and promises nothing.
  await list(s);
  const bare = await row(s);
  check("the finished class is listed", !!bare, (bare ?? "").slice(0, 100));
  check("nothing shared yet: the row says so", !!bare && bare.includes("Nothing has been added to this class yet.") && !bare.includes("Covered:"));
  check("the cancelled or coming classes are not mixed in: the newest is first", await s.$eval(".cc-row .st-slot-title", (e, t) => e.textContent.trim() === t, title));

  // The teacher shares a report and publishes a note.
  const shared = await priya.put(`sessions/${sessionId}/report`, { covered, homework, nextSteps: null, understanding: null, share: true, rowVersion: null });
  const note = await priya.post(`sessions/${sessionId}/notes`, { title: noteTitle, bodyMarkdown: "Sodium is 1+, chloride is 1−.", visibility: "Participants", availableOffline: false, rowVersion: null });
  const published = note.ok ? await priya.post(`notes/${note.body.id}/publish`) : note;
  check("setup: report shared and note published", shared.ok && published.ok, `${shared.status} ${note.status} ${published.status}`);

  await list(s);
  const full = await row(s);
  check("the row says what was covered and the homework", !!full && full.includes(`Covered: ${covered}`) && full.includes(`Homework: ${homework}`), (full ?? "").slice(0, 160));
  check("the row links to the class report and the note", !!full && full.includes("Class report") && full.includes("1 note"));
  check("desktop: nothing runs off the screen", await noOverflow(s));
  await screenshot(s, "completed-classes-desktop");
  await axe(s, "Completed classes (desktop)");

  // Narrowing: a word from the report, a note's title, a word that matches nothing, a subject.
  const all = await rows(s);
  await type(s, `six examples (${tag})`);
  check("search: found by what was covered", (await rows(s)) === 1 && !!(await row(s)));
  await type(s, noteTitle);
  check("search: found by a note's title", (await rows(s)) === 1 && !!(await row(s)));
  await type(s, `nothing-like-this-${tag}`);
  const none = await s.evaluate(() => document.querySelector("main")?.innerText ?? document.body.innerText);
  check("search: no match says so and offers the whole list", none.includes("No class matches") && none.includes("Show all completed classes"));
  await screenshot(s, "completed-classes-no-match-desktop");
  await s.evaluate(() => [...document.querySelectorAll("button")].find((b) => b.textContent.trim() === "Show all completed classes").click());
  await sleep(1200);
  check("search: Show all brings the list back", (await rows(s)) === all && (await s.$eval("#cc-search", (e) => e.value)) === "");
  if (await s.$("#cc-subject")) {
    const picked = await s.$eval("#cc-subject", (e) => { const o = [...e.options].find((x) => x.value); return o ? { value: o.value, name: o.textContent.trim() } : null; });
    await s.select("#cc-subject", picked.value);
    await sleep(1200);
    check(`subject: narrowed to ${picked.name}`, (await rows(s)) >= 1 && (await rows(s)) <= all);
    await s.select("#cc-subject", "");
    await sleep(1200);
  } else console.log("SKIP  subject filter: the demo student's completed classes have one subject");

  // From the row straight to the notes of the class; the class page leads back to the list.
  await list(s);
  await s.evaluate((t) => [...document.querySelectorAll(".cc-row")].find((r) => r.innerText.includes(t)).querySelector('.cc-inside a[href*="tab=notes"]').click(), title);
  await s.waitForSelector("#notes", { timeout: 10000 }).catch(() => {});
  check("the note chip opens the class's notes", s.url().includes(`/sessions/${sessionId}?tab=notes`) && ((await s.$eval("#notes", (e) => e.innerText).catch(() => "")) ?? "").includes(noteTitle));
  check("the class page leads back to Completed classes", await s.$eval(".breadcrumbs a", (a) => a.getAttribute("href") === "/completed-classes" && a.textContent.trim() === "Completed classes"));
  await s.goto(`${BASE_URL}/timetable`, { waitUntil: "networkidle0" });
  check("timetable: a button to Completed classes", await s.$$eval(".page-header a", (a) => a.some((x) => x.getAttribute("href") === "/completed-classes")));

  // Tablet and phone.
  await s.setViewport(viewports.tablet);
  await list(s);
  check("tablet: nothing runs off the screen", await noOverflow(s));
  await screenshot(s, "completed-classes-tablet");
  await s.setViewport(viewports.mobile);
  await list(s);
  check("phone: the class is listed", !!(await row(s)));
  check("phone: nothing runs off the screen", await noOverflow(s));
  check("phone: the links in a row are big enough to tap", await s.$$eval(".cc-inside a", (a) => a.every((x) => x.getBoundingClientRect().height >= 32)));
  await screenshot(s, "completed-classes-mobile");
  await axe(s, "Completed classes (phone)");
  await s.goto(`${BASE_URL}/student`, { waitUntil: "networkidle0" });
  await screenshot(s, "student-home-go-to-mobile");

  // Not a teacher's page.
  const t = await open(users.privateTeacher, viewports.desktop);
  await t.goto(`${BASE_URL}/completed-classes`, { waitUntil: "networkidle0" });
  await sleep(500);
  check("a teacher is refused the page", !(await t.$(".cc-row")) && (t.url().includes("/forbidden") || /access|permission|not allowed/i.test(await t.evaluate(() => document.body.innerText))), t.url());
  const refused = await priya.get("my/completed-classes");
  check("a teacher is refused by the API", refused.status === 403, `${refused.status}`);

  // Cancelled: the class leaves the list.
  const cancelled = await admin.post(`sessions/${sessionId}/cancel`, { reason: "Browser check finished" });
  sessionId = cancelled.ok ? null : sessionId;
  await s.setViewport(viewports.desktop);
  await list(s);
  check("a cancelled class leaves the list", cancelled.ok && !(await row(s)));
  check("no errors in the browser", errors.length === 0, errors.slice(0, 3).join(" | "));
} finally {
  if (sessionId) await admin.post(`sessions/${sessionId}/cancel`, { reason: "Browser check finished" });
  await browser.close();
}
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} checks passed`);
process.exit(failed.length ? 1 : 0);
