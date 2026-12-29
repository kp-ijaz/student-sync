// Attachments sent by the browser itself, as soon as they are chosen (owner request 2026-12-29): doubts (asking and
// replying), a teacher's files on an assignment and a student's handed-in work.
//   1. Ask a doubt: two files chosen while the live connection is down (what a phone's file picker causes) are both
//      attached, once each; a slow upload shows the bar and makes "Send to teacher" wait; a file over 15 MB is refused
//      before sending; the doubt is sent with its files.
//   2. The teacher replies to that doubt with a file.
//   3. Assignment: the teacher attaches a file; the student attaches a file to their work and saves the draft.
//   4. The upload addresses refuse a request without the app's header, a kind that has its own address, and a student
//      attaching to an assignment.
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/attachment-upload.mjs
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { BASE_URL, launch, newPage, signIn, users, viewports, screenshot, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };
async function api(email) {
  const l = await (await fetch(`${API}/api/v1/auth/login`, { method: "POST", headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email, password: demoPassword(), institutionCode: null, client: "e2e" }) })).json();
  const headers = { Authorization: `Bearer ${l.accessToken}` };
  return { get: async (p) => (await fetch(`${API}/api/v1/${p}`, { headers })).json(), del: (p) => fetch(`${API}/api/v1/${p}`, { method: "DELETE", headers }) };
}
const admin = await api(users.admin), fatima = await api(users.fatima);
const assignment = ((await fatima.get("assignments?pageSize=20")).items ?? []).find((a) => a.status === "Published");
if (!assignment) throw new Error("No published assignment for the demo student.");

const tag = Date.now().toString(36);
const dir = fs.mkdtempSync(path.join(os.tmpdir(), "ss-attach-"));
const pdfBytes = (n) => Buffer.concat([Buffer.from("%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n"), Buffer.alloc(n, 0x20), Buffer.from("\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n")]);
const file = (name, bytes) => { const p = path.join(dir, name); fs.writeFileSync(p, bytes); return p; };
const pdf = file(`question ${tag}.pdf`, pdfBytes(200)), slowPdf = file(`long ${tag}.pdf`, pdfBytes(8 * 1024 * 1024)), tooBig = file(`huge ${tag}.pdf`, pdfBytes(16 * 1000 * 1000));
const reply = file(`answer ${tag}.pdf`, pdfBytes(200)), sheet = file(`sheet ${tag}.pdf`, pdfBytes(200)), work = file(`work ${tag}.pdf`, pdfBytes(200));
const png = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../../../src/StudentSync.Web/wwwroot/icons/icon-192.png");

const studentBrowser = await launch(), teacherBrowser = await launch();
const errors = [];
let doubtId = null;
try {
  const { page, consoleErrors } = await newPage(studentBrowser, viewports.mobile);
  await page.evaluateOnNewDocument(() => {
    const Native = window.WebSocket;
    window.__sockets = [];
    window.WebSocket = class extends Native { constructor(...a) { super(...a); window.__sockets.push(this); } };
  });
  await signIn(page, users.fatima);
  const cdp = await page.createCDPSession();
  const slow = (bytesPerSecond) => cdp.send("Network.emulateNetworkConditions", { offline: false, latency: 0, downloadThroughput: -1, uploadThroughput: bytesPerSecond });
  const toasts = (p) => p.evaluate(() => [...document.querySelectorAll(".toast")].map((t) => t.textContent.replace(/\s+/g, " ").trim()).join(" | "));
  const waitToast = async (p, re, ms = 30000) => { const end = Date.now() + ms; let t = ""; while (Date.now() < end) { t = await toasts(p); if (re.test(t)) return t; await sleep(400); } return t; };
  const badges = (p) => p.evaluate(() => [...document.querySelectorAll(".pill-list .badge")].map((b) => b.textContent.replace(/\s+/g, " ").trim()));
  const waitBadges = async (p, n, ms = 30000) => { const end = Date.now() + ms; let b = []; while (Date.now() < end) { b = await badges(p); if (b.length >= n) break; await sleep(400); } return b; };

  // ---- 1. ask a doubt ----
  await page.goto(`${BASE_URL}/doubts/new`, { waitUntil: "networkidle0" });
  await page.waitForSelector("#df");
  await sleep(1200);
  const dropped = await page.evaluate(() => { const live = window.__sockets.filter((s) => s.readyState === 1); live.forEach((s) => s.close()); return live.length; });
  await (await page.$("#df")).uploadFile(pdf, png); // chosen while disconnected
  let names = await waitBadges(page, 2);
  await sleep(3000); // long enough for an unwanted second copy to show
  names = await badges(page);
  check("two files chosen while disconnected are both attached", dropped > 0 && names.length === 2 && names.some((n) => n.includes(`question ${tag}.pdf`)) && names.some((n) => n.includes("icon-192.png")), names.join(", "));

  await (await page.$("#df")).uploadFile(tooBig);
  const refused = await waitToast(page, /larger than 15 MB/, 6000);
  check("a file over 15 MB is refused before sending", /larger than 15 MB/.test(refused) && (await badges(page)).length === 2, refused);

  await slow(2 * 1024 * 1024);
  await (await page.$("#df")).uploadFile(slowPdf);
  await page.waitForFunction(() => { const b = document.getElementById("dup"); return b && !b.hidden; }, { timeout: 10000 });
  await sleep(1500);
  const mid = await page.evaluate(() => { const b = document.getElementById("dup"); return { now: Number(b.querySelector("[role=progressbar]").getAttribute("aria-valuenow")), status: b.querySelector(".upload-status").textContent, send: [...document.querySelectorAll("button")].find((x) => x.textContent.includes("Send to teacher")).disabled }; });
  check("a slow attachment shows its progress", mid.now > 0 && mid.now < 100 && / of 8\.0 MB$/.test(mid.status), JSON.stringify(mid));
  check("Send to teacher waits for the upload", mid.send === true);
  await screenshot(page, "attachment-upload-doubt-mobile");
  names = await waitBadges(page, 3, 60000);
  await slow(-1);
  await sleep(1000);
  check("it is attached when it has arrived", names.length === 3 && await page.evaluate(() => document.getElementById("dup").hidden && ![...document.querySelectorAll("button")].find((x) => x.textContent.includes("Send to teacher")).disabled), names.join(", "));

  await page.type("#dt", `Attachment check ${tag}`);
  await page.type("#dd", "A question with files, written by the browser test.");
  await page.keyboard.press("Tab");
  await sleep(400);
  await Promise.all([page.waitForFunction(() => /\/doubts\/[0-9a-f-]{36}/.test(location.pathname), { timeout: 20000 }).catch(() => {}),
    page.evaluate(() => [...document.querySelectorAll("button")].find((x) => x.textContent.includes("Send to teacher")).click())]);
  doubtId = (page.url().match(/\/doubts\/([0-9a-f-]{36})/) ?? [])[1] ?? null;
  await sleep(1500);
  const sent = doubtId ? await fatima.get(`doubts/${doubtId}`) : null;
  const sentText = JSON.stringify(sent ?? {});
  check("the doubt is sent with its three files", !!doubtId && sentText.includes(`question ${tag}.pdf`) && sentText.includes("icon-192.png") && sentText.includes(`long ${tag}.pdf`), doubtId ?? "not sent");

  // ---- 2. the teacher replies with a file ----
  const teacher = await newPage(teacherBrowser, viewports.desktop);
  await signIn(teacher.page, users.privateTeacher);
  if (doubtId) {
    await teacher.page.goto(`${BASE_URL}/doubts/${doubtId}`, { waitUntil: "networkidle0" });
    await teacher.page.waitForSelector("#dra");
    await sleep(1200);
    await (await teacher.page.$("#dra")).uploadFile(reply);
    const attached = await waitBadges(teacher.page, 1);
    check("the teacher's file is attached to the reply", attached.length === 1 && attached[0].includes(`answer ${tag}.pdf`), attached.join(", "));
    await teacher.page.type("#reply", "Here is the worked answer.");
    await teacher.page.keyboard.press("Tab");
    await sleep(400);
    await teacher.page.evaluate(() => [...document.querySelectorAll("button")].find((x) => x.textContent.trim() === "Reply").click());
    await waitToast(teacher.page, /Reply sent/);
    await sleep(1000);
    check("the reply carries the file", JSON.stringify(await fatima.get(`doubts/${doubtId}`)).includes(`answer ${tag}.pdf`));
  } else { check("the teacher's file is attached to the reply", false, "no doubt"); check("the reply carries the file", false, "no doubt"); }

  // ---- 3. assignment: teacher's file, student's work ----
  await teacher.page.goto(`${BASE_URL}/assignments/${assignment.id}`, { waitUntil: "networkidle0" });
  await teacher.page.waitForSelector("#asf");
  await sleep(1200);
  await (await teacher.page.$("#asf")).uploadFile(sheet);
  const attachedSheet = await waitToast(teacher.page, /File attached/);
  await sleep(1500);
  check("the teacher attaches a file to the assignment", /File attached/.test(attachedSheet) && await teacher.page.evaluate((n) => document.body.textContent.includes(n), `sheet ${tag}.pdf`), attachedSheet);
  await screenshot(teacher.page, "attachment-upload-assignment-desktop");

  // The student's side: whichever demo student still has work to hand in.
  let handedIn = false;
  for (const who of [users.fatima, users.student]) {
    const theirs = ((await (await api(who)).get("assignments?pageSize=20")).items ?? []).filter((a) => a.status === "Published");
    const browser = await launch();
    try {
      const s = await newPage(browser, viewports.mobile);
      await signIn(s.page, who);
      for (const a of theirs) {
        await s.page.goto(`${BASE_URL}/assignments/${a.id}`, { waitUntil: "networkidle0" });
        if (!(await s.page.waitForSelector("#att", { timeout: 5000 }).then(() => true).catch(() => false))) continue;
        await sleep(1200);
        const before = (await badges(s.page)).length;
        await (await s.page.$("#att")).uploadFile(work);
        const mine = await waitBadges(s.page, before + 1);
        check("the student's file is attached to their work", mine.length === before + 1 && mine.some((n) => n.includes(`work ${tag}.pdf`)), mine.join(", "));
        await s.page.evaluate(() => [...document.querySelectorAll("button")].find((x) => x.textContent.trim() === "Save draft").click());
        await sleep(2500);
        await s.page.reload({ waitUntil: "networkidle0" });
        await sleep(1500);
        check("it is kept with the saved draft", (await badges(s.page)).some((n) => n.includes(`work ${tag}.pdf`)), (await badges(s.page)).join(", "));
        handedIn = true;
        break;
      }
    } finally { await browser.close(); }
    if (handedIn) break;
  }
  if (!handedIn) check("the student's file is attached to their work", false, "no demo student has work left to hand in");

  // ---- 4. the upload addresses are not open to others ----
  const probe = (p, url, fields, header = true) => p.evaluate(async (url, fields, header) => {
    const f = new FormData(); for (const [k, v] of Object.entries(fields)) f.append(k, v);
    f.append("file", new File(["%PDF-1.4\n%%EOF\n"], "x.pdf", { type: "application/pdf" }));
    return (await fetch(url, { method: "POST", body: f, headers: header ? { "X-Upload": "1" } : {}, redirect: "manual" })).status;
  }, url, fields, header);
  check("without the app's header it is refused", (await probe(page, "/upload/files", { purpose: "DoubtAttachment" }, false)) === 400);
  check("a kind with its own address is refused", (await probe(page, "/upload/files", { purpose: "Material" })) === 400);
  const asStudent = await probe(page, `/upload/assignments/${assignment.id}/attachments`, {});
  check("a student cannot attach to an assignment", asStudent === 403 || asStudent === 404, `HTTP ${asStudent}`);

  errors.push(...consoleErrors.filter((e) => !/Failed to load resource|WebSocket|onnection/.test(e)), ...teacher.consoleErrors.filter((e) => !/Failed to load resource/.test(e)));
} finally {
  if (doubtId) await admin.del(`doubts/${doubtId}`);
  await studentBrowser.close();
  await teacherBrowser.close();
  fs.rmSync(dir, { recursive: true, force: true });
}
check("no page errors", errors.length === 0, errors.join(" ; "));
const failed = results.filter((r) => !r.ok).length;
console.log(`\n${results.length - failed}/${results.length} checks passed.`);
process.exit(failed ? 1 : 0);
