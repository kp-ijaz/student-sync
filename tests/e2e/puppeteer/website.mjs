// Public website (Admin ▸ Website → /tuition/{code}): publish as admin, then visit signed out at three widths.
// Run on demo data only: it publishes the demo institute's website.
import fs from "node:fs";
import { createRequire } from "node:module";
import { BASE_URL, launch, newPage, signIn, screenshot, users, viewports } from "./browser.mjs";

const axe = fs.readFileSync(createRequire(import.meta.url).resolve("axe-core/axe.min.js"), "utf8");
const browser = await launch();
const problems = [];

const check = async (page, label) => {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - innerWidth);
  if (overflow > 0) problems.push(`${label}: horizontal overflow ${overflow}px`);
  await page.evaluate(axe);
  const found = await page.evaluate(async () => {
    const result = await window.axe.run(document, { runOnly: ["wcag2a", "wcag2aa", "wcag21aa"] });
    return result.violations
      .filter((v) => v.impact === "serious" || v.impact === "critical")
      .map((v) => `${v.id} (${v.nodes.length}) ${v.nodes[0].target}`);
  });
  found.forEach((f) => problems.push(`${label}: axe ${f}`));
};
const clickText = async (page, selector, text) => {
  await page.waitForFunction((s, t) => [...document.querySelectorAll(s)].some((e) => e.textContent.trim() === t), {}, selector, text);
  await page.evaluate((s, t) => [...document.querySelectorAll(s)].find((e) => e.textContent.trim() === t).click(), selector, text);
};
const pause = (ms = 800) => new Promise((r) => setTimeout(r, ms));

const admin = await newPage(browser);
await signIn(admin.page, users.admin);
await admin.page.goto(`${BASE_URL}/admin/website`, { waitUntil: "networkidle0" });
await admin.page.waitForSelector("#w-h");
await pause(1500);
const fill = async (selector, value) => {
  if (!(await admin.page.$eval(selector, (e) => e.value))) await admin.page.type(selector, value);
};
await fill("#w-p", "+91 90000 00000");
await fill("#w-w", "+91 90000 00000");
await fill("#w-a", "A small tuition centre used here as demonstration text.");
await (await admin.page.$("#w-img-about")).uploadFile("../../src/StudentSync.Web/wwwroot/images/welcome/anywhere.jpg");
await admin.page.waitForSelector('img[alt="Current about picture"]');
await check(admin.page, "editor desktop");
await screenshot(admin.page, "website-editor-desktop");

await clickText(admin.page, "[role=tab]", "Teachers and numbers");
await admin.page.waitForSelector(".site-teacher-row input");
for (const box of (await admin.page.$$(".site-teacher-row input")).slice(0, 3)) {
  if (!(await box.evaluate((e) => e.checked))) await box.click();
}
await pause();
await check(admin.page, "editor teachers");
await screenshot(admin.page, "website-editor-teachers");

await clickText(admin.page, "[role=tab]", "Sections");
await admin.page.waitForSelector(".site-list-item");
await pause();
await check(admin.page, "editor sections");

const publishLabel = await admin.page.$eval(".site-status button", (b) => b.textContent.trim());
if (publishLabel === "Save and publish") await clickText(admin.page, ".site-status button", "Save and publish");
await admin.page.waitForFunction(() => document.querySelector(".site-status .badge")?.textContent.trim() === "Published");

await clickText(admin.page, "[role=tab]", "Preview");
await admin.page.waitForSelector(".site-preview .site");
await pause(1200);
await check(admin.page, "editor preview");
await screenshot(admin.page, "website-editor-preview");
const path = await admin.page.$eval(".site-status code", (c) => new URL(c.textContent.trim()).pathname);
await admin.page.setViewport(viewports.mobile);
await pause();
await check(admin.page, "editor preview mobile");
await screenshot(admin.page, "website-editor-mobile");
for (const e of [...admin.consoleErrors, ...admin.failedRequests]) problems.push(`admin: ${e}`);

// Signed out: a fresh context with no cookies.
const context = await browser.createBrowserContext();
for (const [name, viewport] of Object.entries(viewports)) {
  const page = await context.newPage();
  await page.setViewport(viewport);
  page.on("console", (m) => { if (m.type() === "error") problems.push(`${name} console: ${m.text()}`); });
  page.on("response", (r) => { if (r.status() >= 400) problems.push(`${name}: ${r.url()} HTTP ${r.status()}`); });
  const loadImages = () => page.evaluate(async () => {
    const broken = [];
    for (const i of document.images) {
      i.loading = "eager";
      await i.decode().catch(() => broken.push(i.src));
    }
    return broken;
  });
  await page.goto(`${BASE_URL}${path}`, { waitUntil: "networkidle0" });
  await page.waitForSelector(".site h1");
  (await loadImages()).forEach((src) => problems.push(`home ${name}: broken image ${src}`));
  await check(page, `home ${name}`);
  await screenshot(page, `website-home-${name}`);
  const subject = await page.$eval("#classes .site-class-list a", (a) => a.getAttribute("href"));
  await page.goto(`${BASE_URL}${subject}`, { waitUntil: "networkidle0" });
  await page.waitForSelector(".site h1");
  (await loadImages()).forEach((src) => problems.push(`subject ${name}: broken image ${src}`));
  await check(page, `subject ${name} ${subject}`);
  await screenshot(page, `website-subject-${name}`);
  await page.close();
}
// The class picker, teacher pages, search tags and sitemap.
for (const [name, viewport] of Object.entries(viewports)) {
  const page = await context.newPage();
  await page.setViewport(viewport);
  page.on("console", (m) => { if (m.type() === "error") problems.push(`teacher ${name} console: ${m.text()}`); });
  await page.goto(`${BASE_URL}${path}`, { waitUntil: "networkidle0" });
  // Choosing a class shows that class's subjects and hides the others.
  const grades = await page.$$("#classes .site-finder-set > label");
  if (grades.length > 1) {
    await grades.at(-1).click();
    const shown = await page.$$eval("#classes .site-class-list", (lists) => lists.map((l) => getComputedStyle(l).display !== "none"));
    if (shown.filter(Boolean).length !== 1 || !shown.at(-1)) problems.push(`class picker ${name}: ${shown}`);
  }
  const teacher = await page.$eval("#teachers h3 a", (a) => a.getAttribute("href"));
  await page.goto(`${BASE_URL}${teacher}`, { waitUntil: "networkidle0" });
  await page.waitForSelector(".site-profile h1");
  await check(page, `teacher ${name}`);
  await screenshot(page, `website-teacher-${name}`);
  await page.close();
}
// Public information pages must be readable signed out and have their own search metadata.
const informationPages = ["classes", "teachers", "study-planner", "about", "how-it-works", "parents", "trust", "resources", "faq", "contact"];
const sitemapText = await (await fetch(`${BASE_URL}/sitemap.xml`)).text();
for (const [name, viewport] of Object.entries(viewports)) {
  const infoPage = await context.newPage();
  await infoPage.setViewport(viewport);
  for (const slug of informationPages) {
    const url = `${path}/${slug}`;
    const response = await infoPage.goto(`${BASE_URL}${url}`, { waitUntil: "networkidle0" });
    if (response.status() !== 200) problems.push(`${url}: HTTP ${response.status()}`);
    await check(infoPage, `${slug} ${name}`);
    const meta = await infoPage.evaluate(() => ({
      h1: document.querySelectorAll("h1").length,
      description: document.querySelectorAll('meta[name="description"]').length,
      canonical: document.querySelector('link[rel="canonical"]')?.href,
      current: document.querySelector('.site-info-nav [aria-current="page"]')?.getAttribute("href"),
      schema: JSON.parse(document.querySelector('script[type="application/ld+json"]').textContent)["@graph"],
    }));
    if (meta.h1 !== 1 || meta.description !== 1 || !meta.canonical?.endsWith(url) || meta.current !== url)
      problems.push(`${url} ${name}: invalid page metadata ${JSON.stringify(meta)}`);
    if (!meta.schema.some(n => n["@type"] === "BreadcrumbList")) problems.push(`${url}: missing breadcrumbs`);
    if (!sitemapText.includes(url)) problems.push(`${url}: missing from sitemap`);
  }
  await infoPage.close();
}
// Filters must recover from an empty result; the planner must include every subject.
const optionsPage = await context.newPage();
await optionsPage.goto(`${BASE_URL}${path}/classes`, { waitUntil: "networkidle0" });
if (await optionsPage.$('[data-directory-item]')) {
  await optionsPage.type('[data-directory-search]', 'zz-no-matching-subject');
  if (!(await optionsPage.$eval('[data-directory-empty]', el => !el.hidden))) problems.push('class finder: missing empty state');
  await optionsPage.click('.site-directory-tools [data-directory-reset]');
  if (!(await optionsPage.$$eval('[data-directory-item]', items => items.some(el => !el.hidden)))) problems.push('class finder: reset failed');
}
await optionsPage.goto(`${BASE_URL}${path}/study-planner`, { waitUntil: "networkidle0" });
await optionsPage.type('#planner-subjects', 'Mathematics, English, Science, History, Geography');
await optionsPage.click('.site-planner-form button[type="submit"]');
const plan = await optionsPage.$eval('[data-plan-days]', el => el.textContent);
for (const subject of ['Mathematics', 'English', 'Science', 'History', 'Geography']) {
  if (!plan.includes(subject)) problems.push(`study planner: missing ${subject}`);
}
await optionsPage.type('#planner-subjects', ', Extra');
if (!(await optionsPage.$eval('[data-plan-result]', el => el.hidden))) problems.push('study planner: stale plan remains visible');
await optionsPage.click('.site-planner-form button[type="submit"]');
if (!(await optionsPage.$eval('[data-planner-error]', el => el.textContent.includes('five')))) problems.push('study planner: subject limit missing');
await optionsPage.close();
const seo = await context.newPage();
for (const url of [path, `${path}/class-10/mathematics`]) {
  await seo.goto(`${BASE_URL}${url}`, { waitUntil: "networkidle0" });
  const tags = await seo.evaluate(() => ({
    title: document.title,
    description: document.querySelectorAll('meta[name="description"]').length,
    canonical: document.querySelector('link[rel="canonical"]')?.href,
    image: document.querySelector('meta[property="og:image"]')?.content,
    types: JSON.parse(document.querySelector('script[type="application/ld+json"]').textContent)["@graph"].map((n) => n["@type"]).join(),
    h1: document.querySelectorAll("h1").length,
  }));
  console.log("seo:", JSON.stringify(tags));
  if (tags.description !== 1 || tags.h1 !== 1 || !tags.canonical?.endsWith(url)) problems.push(`seo ${url}: ${JSON.stringify(tags)}`);
}
for (const file of ["robots.txt", "sitemap.xml"]) {
  const response = await fetch(`${BASE_URL}/${file}`);
  console.log(`${file}: ${response.status}\n${(await response.text()).slice(0, 400)}`);
}
for (const missing of [`${path}/not-a-page`, `${path}/class-1/nothing`, `${path}/teachers/nobody`, "/tuition/no-such-centre"]) {
  const response = await fetch(`${BASE_URL}${missing}`);
  if (response.status !== 404) problems.push(`${missing}: expected 404, got ${response.status}`);
}

const page = await context.newPage();
await page.goto(`${BASE_URL}${path}`, { waitUntil: "networkidle0" });
await Promise.all([page.waitForNavigation({ waitUntil: "networkidle0" }), page.click(".site-hero .btn-accent")]);
console.log("demo button opens:", new URL(page.url()).pathname);
await page.goto(`${BASE_URL}/tuition/no-such-centre`, { waitUntil: "networkidle0" });
console.log("unknown centre:", await page.$eval("body", (b) => b.innerText.split("\n").filter(Boolean)[0]));
await browser.close();
console.log("site path:", path);
console.log(problems.length ? problems.join("\n") : "no problems found");

if (problems.length) process.exitCode = 1;
