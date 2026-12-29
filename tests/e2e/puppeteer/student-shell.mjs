// The student's phone shell and home shortcuts (owner request 2026-12-29):
//   1. the bottom bar has a fifth tab, Messages, for students only (other roles keep four);
//   2. "Go to" on the student home is a grid of six equal, aligned tiles, three across, at every size.
// Needs the API (:5080) and web (:5090) running with the demo data. Run: node puppeteer/student-shell.mjs
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { BASE_URL, launch, newPage, signIn, users, viewports, screenshot } from "./browser.mjs";

const results = [];
const check = (name, ok, detail = "") => { results.push({ name, ok }); console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? ` — ${detail}` : ""}`); };
const axeSource = fs.readFileSync(path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../node_modules/axe-core/axe.min.js"), "utf8");
const axe = async (page, label) => {
  await page.evaluate(axeSource);
  const result = await page.evaluate(() => window.axe.run(document, { runOnly: ["wcag2a", "wcag2aa", "wcag21aa"] }));
  const bad = result.violations.filter((v) => v.impact === "serious" || v.impact === "critical");
  check(`axe ${label}: no serious/critical violations`, bad.length === 0, bad.map((v) => `${v.id} (${v.nodes.length}): ${v.nodes.map((n) => n.target.join(" ")).join(" ; ")}`).join(", "));
};
const noOverflow = (page) => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1);
const tabs = (page) => page.$$eval(".tabbar a", (as) => as.map((a) => { const r = a.getBoundingClientRect(); return { label: a.querySelector(".tab-label").textContent.trim(), href: a.getAttribute("href"), selected: a.classList.contains("selected"), w: Math.round(r.width), h: Math.round(r.height), labelCut: a.classList.contains("selected") && a.querySelector(".tab-label").scrollWidth > a.querySelector(".tab-label").clientWidth + 1 }; }));

const browser = await launch();
const other = await launch();
const errors = [];
try {
  const { page, consoleErrors, failedRequests } = await newPage(browser, viewports.mobile);
  await signIn(page, users.fatima);
  await page.waitForSelector(".go-grid", { timeout: 20000 });

  // ---- 1. the bottom bar ----
  for (const width of [320, 375, 430, 768]) {
    await page.setViewport({ width, height: 812, deviceScaleFactor: 2, isMobile: true, hasTouch: true });
    await page.goto(`${BASE_URL}/student`, { waitUntil: "networkidle0" });
    await page.waitForSelector(".tabbar a");
    const t = await tabs(page);
    check(`${width}px: five tabs in order`, t.map((x) => x.label).join(" · ") === "Home · Subjects · Learning · Doubts · Messages", t.map((x) => x.label).join(" · "));
    check(`${width}px: every tab is a full touch target`, t.every((x) => x.w >= 44 && x.h >= 44), t.map((x) => `${x.w}×${x.h}`).join(" "));
    check(`${width}px: the bar and page fit`, await noOverflow(page));
  }
  await page.setViewport(viewports.mobile);
  for (const [label, href] of [["Messages", "/messages"], ["Learning", "/learning"], ["Doubts", "/doubts"], ["Subjects", "/subjects"]]) {
    await page.goto(`${BASE_URL}${href}`, { waitUntil: "networkidle0" });
    await page.waitForSelector(".tabbar a.selected");
    const sel = (await tabs(page)).find((x) => x.selected);
    check(`${label}: its tab is selected and its label is shown whole`, sel?.label === label && !sel.labelCut, JSON.stringify(sel));
  }
  await page.goto(`${BASE_URL}/announcements`, { waitUntil: "networkidle0" });
  check("Announcements sits under the Messages tab", (await tabs(page)).find((x) => x.selected)?.label === "Messages");
  await page.goto(`${BASE_URL}/student`, { waitUntil: "networkidle0" });
  await page.waitForSelector(".tabbar a[href='/messages']");
  await Promise.all([page.waitForFunction(() => location.pathname === "/messages", { timeout: 15000 }), page.click(".tabbar a[href='/messages']")]);
  check("tapping Messages opens messages", new URL(page.url()).pathname === "/messages");
  await new Promise((r) => setTimeout(r, 600)); // the selected pill slides across
  await screenshot(page, "student-shell-messages-mobile");
  await axe(page, "messages with five tabs (phone)");

  // ---- 2. Go to ----
  for (const [name, viewport] of [["small phone", { width: 320, height: 700, deviceScaleFactor: 2, isMobile: true, hasTouch: true }], ...Object.entries(viewports)]) {
    await page.setViewport(viewport);
    await page.goto(`${BASE_URL}/student`, { waitUntil: "networkidle0" });
    await page.waitForSelector(".go-grid .go-tile");
    const g = await page.$$eval(".go-grid .go-tile", (as) => as.map((a) => { const r = a.getBoundingClientRect(), i = a.querySelector(".icon-tile").getBoundingClientRect(), s = a.querySelector("span:last-child"); return { label: s.textContent.trim(), href: a.getAttribute("href"), x: Math.round(r.left), y: Math.round(r.top), w: Math.round(r.width), h: Math.round(r.height), iconY: Math.round(i.top - r.top), iconCentre: Math.round(i.left + i.width / 2 - (r.left + r.width / 2)), cut: s.scrollWidth > s.clientWidth + 1 }; }));
    const rows = [...new Set(g.map((x) => x.y))], cols = [...new Set(g.map((x) => x.x))];
    check(`${name}: six tiles, three across in two rows`, g.length === 6 && rows.length === 2 && cols.length === 3, `${g.length} tiles, ${cols.length}×${rows.length}`);
    check(`${name}: tiles are the same size`, new Set(g.map((x) => x.w)).size <= 2 && Math.max(...g.map((x) => x.w)) - Math.min(...g.map((x) => x.w)) <= 1 && new Set(g.map((x) => x.h)).size === 1, g.map((x) => `${x.w}×${x.h}`).join(" "));
    check(`${name}: icons line up and sit in the middle`, new Set(g.map((x) => x.iconY)).size === 1 && g.every((x) => Math.abs(x.iconCentre) <= 1));
    check(`${name}: no label is cut and each tile is a touch target`, g.every((x) => !x.cut && x.w >= 44 && x.h >= 44), g.filter((x) => x.cut).map((x) => x.label).join(", "));
    check(`${name}: the home fits`, await noOverflow(page));
    await screenshot(page, `student-shell-home-${name.replace(" ", "-")}`);
    if (name === "mobile") {
      check("the shortcuts go to places the bottom bar does not already have", g.map((x) => x.href).join(" ") === "/timetable /assignments /exams /videos /learning-plan /play", g.map((x) => x.href).join(" "));
      await axe(page, "student home (phone)");
      const el = await page.evaluateHandle(() => document.querySelector(".go-grid").closest("section"));
      await el.screenshot({ path: path.resolve(path.dirname(fileURLToPath(import.meta.url)), "screenshots/student-shell-goto-mobile.png") });
    }
    if (name === "desktop") await axe(page, "student home (desktop)");
  }
  for (const tile of ["/timetable", "/assignments", "/exams", "/videos", "/learning-plan", "/play"]) {
    const res = await page.goto(`${BASE_URL}${tile}`, { waitUntil: "networkidle0" });
    check(`${tile} opens for a student`, res.status() === 200 && new URL(page.url()).pathname === tile, `${res.status()} ${new URL(page.url()).pathname}`);
  }

  // ---- other roles keep four tabs ----
  for (const [role, email] of [["teacher", users.privateTeacher], ["admin", users.admin]]) {
    const o = await newPage(other, viewports.mobile);
    await signIn(o.page, email);
    await o.page.waitForSelector(".tabbar a");
    const t = await tabs(o.page);
    check(`${role}: still four tabs, no Messages tab`, t.length === 4 && !t.some((x) => x.label === "Messages"), t.map((x) => x.label).join(" · "));
    errors.push(...o.consoleErrors, ...o.failedRequests);
    await o.page.goto(`${BASE_URL}/account/logout`, { waitUntil: "networkidle0" }).catch(() => {});
    const cookies = await o.page.cookies(); if (cookies.length) await o.page.deleteCookie(...cookies);
    await o.page.close();
  }
  errors.push(...consoleErrors, ...failedRequests);
} finally {
  await browser.close();
  await other.close();
}
console.log(errors.length ? `\nConsole errors / failed requests:\n${errors.join("\n")}` : "\nNo console errors or failed requests.");
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} checks passed.`);
process.exit(failed.length || errors.length ? 1 : 0);
