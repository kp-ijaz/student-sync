// A file chosen while the connection was down must not be lost (owner report 2026-12-29: on a phone the file picker
// puts the browser in the background, the live connection drops, and the form then behaved as if no file was chosen).
// This covers FilePicker, the input still used for small pictures and reports. On Question bank ▸ New question (a
// teacher): drops the connection, chooses the picture, lets the page reconnect: the picture is there, once. Then the
// ordinary case (connection up). Videos, recordings, materials and attachments upload directly (video-upload.mjs,
// attachment-upload.mjs). The question itself is never saved.
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/upload-after-reconnect.mjs
import path from "node:path";
import { fileURLToPath } from "node:url";
import { BASE_URL, launch, newPage, signIn, users, viewports } from "./browser.mjs";

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };
const png = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../../../src/StudentSync.Web/wwwroot/icons/icon-192.png");

const browser = await launch();
const errors = [];
try {
  const { page } = await newPage(browser, viewports.desktop);
  // Keep hold of the live connection so the test can drop it the way a backgrounded phone does.
  await page.evaluateOnNewDocument(() => {
    const Native = window.WebSocket;
    window.__sockets = [];
    window.WebSocket = class extends Native { constructor(...a) { super(...a); window.__sockets.push(this); } };
  });
  page.on("pageerror", (e) => errors.push(String(e)));
  await signIn(page, users.privateTeacher);
  const open = async () => {
    await page.goto(`${BASE_URL}/questions`, { waitUntil: "networkidle0" });
    await sleep(1200);
    await page.evaluate(() => [...document.querySelectorAll("button")].find((b) => b.textContent.includes("New question")).click());
    await page.waitForSelector("#qimg");
    await sleep(600);
  };
  // The picture's row: its Remove button appears once the server has the file.
  const pictures = () => page.evaluate(() => document.getElementById("qimg").closest(".field").querySelectorAll("button").length);
  const waitPicture = () => page.waitForFunction(() => document.getElementById("qimg")?.closest(".field").querySelectorAll("button").length > 0, { timeout: 20000 }).catch(() => {});

  await open();
  const dropped = await page.evaluate(() => { const live = window.__sockets.filter((s) => s.readyState === 1); live.forEach((s) => s.close()); return live.length; });
  check("the live connection was dropped", dropped > 0, `${dropped} socket(s)`);
  await (await page.$("#qimg")).uploadFile(png); // chosen while disconnected
  await page.waitForFunction(() => window.__sockets.some((s) => s.readyState === 1), { timeout: 30000 });
  await waitPicture();
  await sleep(3000);
  check("a picture chosen while disconnected arrives", (await pictures()) === 1, `${await pictures()} picture row(s)`);

  // The ordinary case: connection up.
  await open();
  await (await page.$("#qimg")).uploadFile(png);
  await waitPicture();
  await sleep(3000);
  check("with the connection up the picture arrives", (await pictures()) === 1, `${await pictures()} picture row(s)`);
} finally {
  await browser.close();
}
// The framework itself reports the choice it could not send while the connection was down.
check("no page errors", errors.filter((e) => !/Connected' State/.test(e)).length === 0, errors.join(" ; "));
const failed = results.filter((r) => !r.ok).length;
console.log(`\n${results.length - failed}/${results.length} checks passed.`);
process.exit(failed ? 1 : 0);
