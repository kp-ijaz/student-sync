// A file chosen while the connection was down must not be lost (owner report 2026-12-29: on a phone the file picker
// puts the browser in the background, the live connection drops, and the form then behaved as if no file was chosen).
// On Ask a doubt (a student): drops the connection, attaches a file, lets the page reconnect: the attachment appears,
// once. Then the ordinary case (connection up) still attaches it exactly once. Every small file input in the app is the
// same FilePicker component (videos, recordings and materials upload directly: video-upload.mjs). Nothing is sent to a
// teacher: the doubt itself is never submitted.
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/upload-after-reconnect.mjs
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { BASE_URL, launch, newPage, signIn, users, viewports } from "./browser.mjs";

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };

const dir = fs.mkdtempSync(path.join(os.tmpdir(), "ss-upload-"));
const file = path.join(dir, "my question.pdf");
fs.writeFileSync(file, "%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n");

const browser = await launch();
const errors = [];
try {
  const { page } = await newPage(browser, viewports.mobile);
  // Keep hold of the live connection so the test can drop it the way a backgrounded phone does.
  await page.evaluateOnNewDocument(() => {
    const Native = window.WebSocket;
    window.__sockets = [];
    window.WebSocket = class extends Native { constructor(...a) { super(...a); window.__sockets.push(this); } };
  });
  page.on("pageerror", (e) => errors.push(String(e)));
  await signIn(page, users.fatima);
  const open = async () => { await page.goto(`${BASE_URL}/doubts/new`, { waitUntil: "networkidle0" }); await page.waitForSelector("#df"); await sleep(1200); };
  const attached = () => page.evaluate(() => [...document.querySelectorAll(".pill-list .badge")].map((b) => b.textContent.trim()));

  await open();
  const dropped = await page.evaluate(() => { const live = window.__sockets.filter((s) => s.readyState === 1); live.forEach((s) => s.close()); return live.length; });
  check("the live connection was dropped", dropped > 0, `${dropped} socket(s)`);
  await (await page.$("#df")).uploadFile(file); // chosen while disconnected
  await page.waitForFunction(() => window.__sockets.some((s) => s.readyState === 1), { timeout: 30000 });
  await page.waitForFunction(() => document.querySelectorAll(".pill-list .badge").length > 0, { timeout: 15000 }).catch(() => {});
  await sleep(4000); // long enough for a second, unwanted copy to show
  let names = await attached();
  check("a file chosen while disconnected is attached", names.includes("my question.pdf"), names.join(", ") || "(nothing attached)");
  check("it is attached once", names.length === 1, `${names.length} attachment(s)`);

  // The ordinary case: connection up, nothing is sent twice.
  await open();
  await (await page.$("#df")).uploadFile(file);
  await page.waitForFunction(() => document.querySelectorAll(".pill-list .badge").length > 0, { timeout: 15000 }).catch(() => {});
  await sleep(4000);
  names = await attached();
  check("with the connection up the file is attached", names.includes("my question.pdf"), names.join(", ") || "(nothing attached)");
  check("and only once", names.length === 1, `${names.length} attachment(s)`);
} finally {
  await browser.close();
  fs.rmSync(dir, { recursive: true, force: true });
}
// The framework itself reports the choice it could not send while the connection was down.
check("no page errors", errors.filter((e) => !/Connected' State/.test(e)).length === 0, errors.join(" ; "));
const failed = results.filter((r) => !r.ok).length;
console.log(`\n${results.length - failed}/${results.length} checks passed.`);
process.exit(failed ? 1 : 0);
