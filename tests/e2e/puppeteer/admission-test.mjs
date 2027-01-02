// The admission test (owner request 2027-01-02), end to end in real browsers:
//   1. The admin makes a paper, uploads the Class 12 question list (docs/admission-tests), cannot save it until the
//      right answer of every question is ticked, and sends the paper to a newly admitted student.
//   2. The student's home opens with the popup; "Later" closes it and "Attend your exam" stays on the home. Started,
//      the test has no menu and every other page leads back to it. Answers are bubbles; handing in shows the marks.
//   3. The parent sees the marks on the family home and opens every answer. The admin sees them too.
// Phone for the student and parent, desktop for the admin; screenshots in screenshots/. Everything made here (student,
// parent, paper) is removed at the end. It writes data, so it refuses any address but this machine.
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/admission-test.mjs
import path from "node:path";
import { fileURLToPath } from "node:url";
import { BASE_URL, SCREENSHOT_DIR, launch, newPage, signIn, users, viewports, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
if (!/^http:\/\/(localhost|127\.0\.0\.1)(:\d+)?$/.test(BASE_URL) || !/^http:\/\/(localhost|127\.0\.0\.1)(:\d+)?$/.test(API))
  throw new Error("This check creates and deletes a student, a parent and a paper: run it against this machine only.");
const here = path.dirname(fileURLToPath(import.meta.url));
const questionsFile = path.resolve(here, "../../../docs/admission-tests/class-12.txt");
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail = "") => { results.push(ok); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };
const text = (page) => page.evaluate(() => document.body.innerText.replace(/\s+/g, " "));
const clickText = (page, selector, label) => page.evaluate((s, l) => { const b = [...document.querySelectorAll(s)].find((x) => x.innerText.trim().startsWith(l)); if (!b) return false; b.click(); return true; }, selector, label);
const setValue = (page, selector, value) => page.$eval(selector, (e, v) => { e.value = v; e.dispatchEvent(new Event("change", { bubbles: true })); }, value);
const noOverflow = (page) => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1);
const shot = (page, name) => page.screenshot({ path: path.join(SCREENSHOT_DIR, `${name}.png`), fullPage: true });

const login = await (await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email: users.admin, password: demoPassword(), institutionCode: null, client: "e2e" }) })).json();
const headers = { Authorization: `Bearer ${login.accessToken}`, "Content-Type": "application/json" };
const call = async (method, p, body) => { const r = await fetch(`${API}/api/v1/${p}`, { method, headers, body: body ? JSON.stringify(body) : undefined });
  const t = await r.text(); let parsed = null; try { parsed = t ? JSON.parse(t) : null; } catch { parsed = t; } return { ok: r.ok, status: r.status, body: parsed }; };

const tag = Math.random().toString(36).slice(2, 8);
const studentName = `Admit ${tag} (Demo Student)`, paperTitle = `Initial assessment ${tag}`;
const studentEmail = `admit-${tag}@horizon.example.test`, parentEmail = `admit-parent-${tag}@horizon.example.test`;
const student = (await call("POST", "students", { fullName: studentName, email: studentEmail, studentCode: `AT-${tag}`, timeZoneId: "Asia/Dubai" })).body;
if (!student?.id) throw new Error(`The student was not created: ${JSON.stringify(student)}`);
const parent = await call("POST", "parents", { fullName: `Admit Parent ${tag}`, email: parentEmail, studentId: student.id, relationship: "Mother" });
if (!parent.ok) throw new Error(`The parent was not created: ${parent.status} ${JSON.stringify(parent.body)}`);
let paperId = null;

/** First sign-in with a one-time password: choose an own password, land on the home page. */
async function firstSignIn(page, email, oneTime) {
  await page.goto(`${BASE_URL}/login`, { waitUntil: "networkidle0" });
  await page.type("input[type=email], #email", email);
  await page.type("input[type=password]", oneTime);
  await Promise.all([page.waitForNavigation({ waitUntil: "networkidle0" }), page.click("button[type=submit]")]);
  await page.waitForSelector("#cur"); await sleep(800);
  await page.type("#cur", oneTime);
  await page.type("#new", demoPassword());
  await page.type("#confirm", demoPassword());
  await page.$eval("#confirm", (e) => e.blur());
  await Promise.all([page.waitForNavigation({ waitUntil: "networkidle0", timeout: 20000 }).catch(() => {}), clickText(page, "button[type=submit]", "Update password")]);
  await sleep(1500);
}

const browsers = [await launch(), await launch(), await launch()];
const [adminBrowser, studentBrowser, parentBrowser] = browsers;
const errors = [];
const watch = async (browser, viewport) => {
  const { page } = await newPage(browser, viewport);
  page.on("pageerror", (e) => errors.push(e.message));
  page.on("console", (m) => { if (m.type() === "error") errors.push(m.text()); });
  return page;
};
try {
  // ---- 1. The admin: paper, questions, answers, send ----
  const a = await watch(adminBrowser, viewports.desktop);
  await signIn(a, users.admin);
  await a.goto(`${BASE_URL}/admin/admission-tests`, { waitUntil: "networkidle0" });
  await a.waitForSelector("#adm-new");
  check("admin: the menu has Admission tests", await a.evaluate(() => [...document.querySelectorAll("a")].some((x) => x.getAttribute("href") === "/admin/admission-tests" && x.innerText.includes("Admission tests"))));
  // The centre's own lists are there without uploading: answers to tick on the paper, no sending before that.
  const builtIn = await a.$$eval(".adm-paper", (c) => c.filter((x) => x.innerText.includes("Initial Assessment – Class 1")).map((x) => ({ href: x.getAttribute("href"), text: x.innerText.replace(/\s+/g, " ") })));
  check("admin: the Class 11 and Class 12 question lists are there as papers with 20 questions each", builtIn.length === 2 && builtIn.every((b) => b.text.includes("20 questions")), builtIn.map((b) => b.text.slice(0, 60)).join(" | "));
  const waiting = builtIn.find((b) => /answers? to tick/.test(b.text));
  if (waiting) {
    await a.goto(`${BASE_URL}${waiting.href}`, { waitUntil: "networkidle0" });
    await a.waitForSelector("#adm-tick");
    const before = await a.$$eval(".adm-keyed.todo", (q) => q.length);
    check("admin: a paper with answers missing cannot be sent", await a.$eval("#adm-send", (b) => b.disabled) && (await a.$eval("#adm-save-answers", (b) => b.disabled)));
    await shot(a, "admission-test-admin-tick-desktop");
    await a.evaluate(() => document.querySelector(".adm-keyed.todo input[type=checkbox]").click());
    await a.waitForFunction(() => !document.querySelector("#adm-save-answers").disabled, { timeout: 10000 });
    await a.click("#adm-save-answers");
    await a.waitForFunction((n) => document.querySelectorAll(".adm-keyed.todo").length === n - 1, { timeout: 15000 }, before);
    check("admin: a ticked answer is saved and one fewer is left", (await a.$$eval(".adm-keyed.todo", (q) => q.length)) === before - 1, `${before} → ${before - 1}`);
    await a.setViewport(viewports.mobile);
    await sleep(400);
    check("admin ticking: nothing wider than the phone", await noOverflow(a));
    await shot(a, "admission-test-admin-tick-mobile");
    await a.setViewport(viewports.desktop);
    await a.goto(`${BASE_URL}/admin/admission-tests`, { waitUntil: "networkidle0" });
    await a.waitForSelector("#adm-new");
  }
  await a.click("#adm-new");
  await a.waitForSelector("#ap-title");
  await a.type("#ap-title", paperTitle);
  const grade = await a.$eval("#ap-grade", (s) => [...s.options].find((o) => /12/.test(o.textContent))?.value ?? s.options[1].value);
  await a.select("#ap-grade", grade);
  check("admin: the time allowed starts at 20 minutes", (await a.$eval("#ap-min", (e) => e.value)) === "20");
  await a.type("#ap-ins", "Read each question carefully. Choose one answer for each question.");
  await a.$eval("#ap-ins", (e) => e.blur());
  await Promise.all([a.waitForFunction(() => /\/admin\/admission-tests\/[0-9a-f-]{36}$/.test(location.pathname), { timeout: 15000 }), a.click("#adm-new-save")]);
  paperId = a.url().split("/").pop();
  await a.waitForSelector("#adm-send");
  check("admin: a paper without questions cannot be sent", await a.$eval("#adm-send", (b) => b.disabled));

  await a.click("#adm-add");
  await a.waitForSelector("#adm-file");
  await (await a.$("#adm-file")).uploadFile(questionsFile);
  await a.waitForSelector("#adm-save-questions", { timeout: 15000 });
  const read = await text(a);
  check("admin: the uploaded list is read: 20 questions, no answer ticked", read.includes("Found 20 questions") && read.includes("20 questions have no right answer ticked yet"), read.match(/Found[^.]*\./)?.[0]);
  await shot(a, "admission-test-admin-read-desktop");
  // Every part needs a subject: take the recognised one, else the first in the list.
  for (const id of await a.$$eval(".adm-read-section select", (s) => s.filter((x) => !x.value).map((x) => x.id))) await a.select(`#${id}`, await a.$eval(`#${id}`, (s) => s.options[1].value));
  await a.click("#adm-save-questions");
  await sleep(800);
  check("admin: the questions are not saved while an answer is missing", (await a.$("#adm-save-questions")) !== null && (await text(a)).includes("Tick the right answer of every question first"));
  // The key for this check: option B of every question.
  const ticked = await a.evaluate(() => { let n = 0; for (const q of document.querySelectorAll(".adm-read .adm-keyed")) { q.querySelectorAll("input[type=checkbox]")[1].click(); n++; } return n; });
  await a.waitForFunction(() => document.body.innerText.includes("Every question has its right answer"), { timeout: 10000 });
  check("admin: every question got its right answer", ticked === 20, String(ticked));
  await a.click("#adm-save-questions");
  await a.waitForFunction(() => document.querySelectorAll(".adm-key").length === 20, { timeout: 15000 });
  check("admin: the paper shows 20 questions with the right answer of each", (await a.$$eval(".adm-key li.right", (l) => l.length)) === 20);
  await shot(a, "admission-test-admin-paper-desktop");

  await a.click("#adm-send");
  await a.waitForSelector("#as-student", { timeout: 10000 });
  check("admin: the newly admitted student is offered", await a.$eval("#as-student", (s, id) => [...s.options].some((o) => o.value === id), student.id));
  await a.select("#as-student", student.id);
  await shot(a, "admission-test-admin-send-desktop");
  await a.click("#adm-send-go");
  await a.waitForFunction((n) => document.body.innerText.includes(`Sent to ${n}`), { timeout: 10000 }, studentName);
  check("admin: the test is sent", true);
  const again = await call("POST", `admission-tests/papers/${paperId}/send`, { studentId: student.id, lastDayUtc: null });
  check("server: the same student cannot be sent a second test", again.status === 409, String(again.status));

  // ---- 2. The student ----
  const s = await watch(studentBrowser, viewports.mobile);
  await firstSignIn(s, studentEmail, student.temporaryPassword);
  check("student: the home opens after choosing a password", s.url().endsWith("/student"), s.url());
  await s.waitForFunction(() => !!document.querySelector(".modal") && document.querySelector(".modal").innerText.includes("Start the test"), { timeout: 15000 }).catch(() => {});
  const popup = await s.$eval(".modal", (m) => m.innerText.replace(/\s+/g, " ")).catch(() => "");
  check("student: the popup opens by itself with the instructions, Start and Later", popup.includes(paperTitle) && popup.includes("20 questions") && popup.includes("20 minutes") && popup.includes("Read each question carefully") && popup.includes("Later") && popup.includes("Start the test"), popup.slice(0, 120));
  await shot(s, "admission-test-student-popup-mobile");
  await clickText(s, ".modal button", "Later");
  await sleep(600);
  check("student: after Later the popup is closed and \"Attend your exam\" stays on the home", (await s.$(".modal")) === null && (await s.$eval(".adm-call", (c) => c.innerText)).includes("Attend your exam"));
  check("student home: nothing wider than the phone", await noOverflow(s));
  await shot(s, "admission-test-student-home-mobile");
  // To the exam list and back by the app's own links, as a student moves (the same visit).
  await s.evaluate(() => document.querySelector('a[href="/exams"]').click());
  await s.waitForFunction(() => location.pathname === "/exams", { timeout: 15000 });
  await sleep(1500);
  check("student: the admission test is not in the ordinary exam list", !(await text(s)).includes(paperTitle));
  // The popup is shown once each time the app is opened, not on every return to the home.
  await s.evaluate(() => [...document.querySelectorAll('a[href="/student"]')][0].click());
  await s.waitForSelector(".adm-call button", { timeout: 15000 });
  await sleep(800);
  check("student: the popup does not come back when moving between pages", (await s.$(".modal")) === null);
  if ((await s.$(".modal")) === null) await s.click(".adm-call button");
  await s.waitForSelector(".modal a.btn-primary");
  await Promise.all([s.waitForFunction(() => location.pathname === "/admission-test" && !!document.querySelector(".adm-take"), { timeout: 20000 }), s.click(".modal a.btn-primary")]);
  check("student: the test fills the screen: no menu, no tabs", (await s.$(".sidebar, .tabbar, .bottom-nav, nav.tabs")) === null && (await s.$(".exam-top")) !== null);
  check("student: 20 questions with answer bubbles and a running clock", (await s.$$eval(".adm-question", (q) => q.length)) === 20 && /^(19|20):\d\d$/.test(await s.$eval(".adm-clock", (c) => c.textContent.trim())), await s.$eval(".adm-clock", (c) => c.textContent.trim()));
  check("student test: nothing wider than the phone", await noOverflow(s));
  // Leaving is not possible: another page leads back to the test.
  s.on("dialog", (d) => d.accept());
  await s.goto(`${BASE_URL}/student`, { waitUntil: "networkidle0" });
  await s.waitForFunction(() => location.pathname === "/admission-test" && !!document.querySelector(".adm-take"), { timeout: 15000 }).catch(() => {});
  check("student: the home page leads back to the test while it is being taken", new URL(s.url()).pathname === "/admission-test", s.url());
  await s.goto(`${BASE_URL}/profile`, { waitUntil: "networkidle0" });
  await s.waitForFunction(() => location.pathname === "/admission-test" && !!document.querySelector(".adm-take"), { timeout: 15000 }).catch(() => {});
  check("student: so does any other page", new URL(s.url()).pathname === "/admission-test", s.url());
  // Option B (right) for the first 12 questions, option A (wrong) for the next 6, nothing for the last 2.
  for (let i = 0; i < 18; i++) {
    await s.evaluate((n, pick) => document.querySelectorAll(".adm-question")[n].querySelectorAll("input")[pick].click(), i, i < 12 ? 1 : 0);
    await s.waitForFunction((n) => document.querySelector(".adm-progress strong").textContent.startsWith(`${n} of`), { timeout: 10000 }, i + 1);
  }
  await s.waitForFunction(() => document.querySelector(".adm-progress").innerText.includes("Answers saved"), { timeout: 10000 });
  check("student: answers are saved as they are chosen (18 of 20)", (await s.$eval(".adm-progress", (p) => p.innerText)).includes("18 of 20"));
  await shot(s, "admission-test-student-taking-mobile");
  // A reload keeps the answers and the clock.
  await s.reload({ waitUntil: "networkidle0" });
  await s.waitForSelector(".adm-take", { timeout: 15000 });
  check("student: after a reload the answers are still there", (await s.$eval(".adm-progress", (p) => p.innerText)).includes("18 of 20"));
  await clickText(s, ".adm-bar-top button", "Hand in");
  await s.waitForSelector(".modal");
  check("student: handing in says how many are not answered", (await s.$eval(".modal", (m) => m.innerText)).includes("2 are not answered yet"));
  await clickText(s, ".modal button", "Hand in");
  await s.waitForSelector(".adm-score", { timeout: 20000 });
  const result = await text(s);
  check("student: the marks are shown at once: 12 of 20", result.includes("12 of 20") && result.includes("Every answer"), (await s.$eval(".adm-score-num", (e) => e.innerText)).replace(/\s+/g, " "));
  check("student: every answer is shown with the right one", (await s.$$eval(".adm-answer", (l) => l.length)) === 20 && (await s.$$eval(".adm-answer.right", (l) => l.length)) === 12 && result.includes("Not answered") && result.includes("Right answer"));
  check("student result: nothing wider than the phone", await noOverflow(s));
  await shot(s, "admission-test-student-result-mobile");
  await s.goto(`${BASE_URL}/student`, { waitUntil: "networkidle0" });
  await s.waitForSelector(".adm-call");
  check("student: the home is open again and shows the marks", new URL(s.url()).pathname === "/student" && (await s.$eval(".adm-call", (c) => c.innerText)).includes("12 of 20") && (await s.$(".modal")) === null);
  await s.setViewport(viewports.desktop);
  await s.goto(`${BASE_URL}/admission-test`, { waitUntil: "networkidle0" });
  await s.waitForSelector(".adm-score");
  await shot(s, "admission-test-student-result-desktop");

  // ---- 3. The parent and the admin ----
  const p = await watch(parentBrowser, viewports.mobile);
  await firstSignIn(p, parentEmail, parent.body.temporaryPassword);
  if (!p.url().endsWith("/parent")) await p.goto(`${BASE_URL}/parent`, { waitUntil: "networkidle0" });
  await p.waitForSelector("#family-admission", { timeout: 15000 }).catch(() => {});
  check("parent: the family home shows the marks", ((await p.$eval("#family-admission", (c) => c.innerText).catch(() => "")) ?? "").includes("12 of 20"));
  await shot(p, "admission-test-parent-home-mobile");
  await Promise.all([p.waitForFunction(() => location.pathname.startsWith("/parent/admission-test/") && !!document.querySelector(".adm-score"), { timeout: 15000 }), p.click("#family-admission a")]);
  check("parent: every answer opens", (await p.$$eval(".adm-answer", (l) => l.length)) === 20 && (await text(p)).includes("12 of 20"));
  check("parent result: nothing wider than the phone", await noOverflow(p));
  await shot(p, "admission-test-parent-result-mobile");

  await a.goto(`${BASE_URL}/admin/admission-tests`, { waitUntil: "networkidle0" });
  await a.waitForSelector("#adm-sent");
  const row = await a.$$eval("#adm-sent tbody tr", (rows, n) => rows.find((r) => r.innerText.includes(n))?.innerText.replace(/\s+/g, " ") ?? "", studentName);
  check("admin: the list of sent tests shows Taken and 12 of 20", row.includes("Taken") && row.includes("12 of 20"), row.slice(0, 140));
  await shot(a, "admission-test-admin-list-desktop");
  await a.goto(`${BASE_URL}/admin/admission-tests/students/${student.id}`, { waitUntil: "networkidle0" });
  await a.waitForSelector(".adm-score", { timeout: 15000 });
  check("admin: the student's answers open", (await a.$$eval(".adm-answer", (l) => l.length)) === 20);
  await a.setViewport(viewports.mobile);
  await a.goto(`${BASE_URL}/admin/admission-tests/${paperId}`, { waitUntil: "networkidle0" });
  await a.waitForSelector(".adm-key");
  check("admin paper: nothing wider than the phone", await noOverflow(a));
  await shot(a, "admission-test-admin-paper-mobile");
  check("no console errors (nothing refused by the browser policy)", errors.length === 0, errors.slice(0, 3).join(" | "));
} finally {
  await Promise.all(browsers.map((b) => b.close()));
  const gone = await call("DELETE", `students/${student.id}`);
  check("cleanup: the student made for the check is deleted", gone.ok, String(gone.status));
  if (parent.body?.id) check("cleanup: the parent is deleted", (await call("DELETE", `parents/${parent.body.id}`)).ok);
  if (paperId) check("cleanup: the paper is taken off the list", (await call("DELETE", `admission-tests/papers/${paperId}`)).ok);
}
const passed = results.filter(Boolean).length;
console.log(`${passed}/${results.length} passed`);
process.exit(passed === results.length ? 0 : 1);
