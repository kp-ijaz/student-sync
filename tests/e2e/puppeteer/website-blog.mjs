// The website's blog (Admin ▸ Website ▸ Blog → /tuition/{code}/blog): write and publish as admin, then read signed out
// at three widths. Run on demo data only: it publishes the demo institute's website and the starter articles.
import fs from "node:fs";
import { createRequire } from "node:module";
import { BASE_URL, launch, newPage, signIn, screenshot, users, viewports } from "./browser.mjs";

const axe = fs.readFileSync(createRequire(import.meta.url).resolve("axe-core/axe.min.js"), "utf8");
const browser = await launch();
const problems = [];
const pause = (ms = 800) => new Promise((r) => setTimeout(r, ms));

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
  await page.waitForFunction((s, t) => [...document.querySelectorAll(s)].some((e) => e.textContent.trim().startsWith(t) && !e.disabled), {}, selector, text);
  await page.evaluate((s, t) => [...document.querySelectorAll(s)].find((e) => e.textContent.trim().startsWith(t) && !e.disabled).click(), selector, text);
};
const toast = (page, text) => page.waitForFunction((t) => document.body.innerText.includes(t), { timeout: 15000 }, text);

// ---------- Admin: write and publish ----------
const admin = await newPage(browser);
await signIn(admin.page, users.admin);
await admin.page.goto(`${BASE_URL}/admin/website`, { waitUntil: "networkidle0" });
await admin.page.waitForSelector("#w-h");
await pause(1500);
if ((await admin.page.$eval(".site-status button", (b) => b.textContent.trim())) === "Save and publish") {
  await clickText(admin.page, ".site-status button", "Save and publish");
  await admin.page.waitForFunction(() => document.querySelector(".site-status .badge")?.textContent.trim() === "Published");
}
const home = await admin.page.$eval(".site-status code", (c) => new URL(c.textContent.trim()).pathname);

// The form under a post needs the website enquiry form; switch it on for the run and put it back afterwards.
const setEnquiryForm = async (on) => {
  await admin.page.goto(`${BASE_URL}/marketing/team`, { waitUntil: "networkidle0" });
  await admin.page.waitForFunction(() => [...document.querySelectorAll("[aria-labelledby=ef-h] button")].some((b) => /^Switch o/.test(b.textContent.trim())));
  await pause(1200);
  const label = await admin.page.$eval("[aria-labelledby=ef-h] button", (b) => b.textContent.trim());
  if ((label === "Switch on") !== on) return false;
  await admin.page.click("[aria-labelledby=ef-h] button");
  await admin.page.waitForFunction((l) => document.querySelector("[aria-labelledby=ef-h] button").textContent.trim() !== l, {}, label);
  return true;
};
const switchedOn = await setEnquiryForm(true);
await admin.page.goto(`${BASE_URL}/admin/website`, { waitUntil: "networkidle0" });
await admin.page.waitForSelector("#w-h");
await pause(1500);

await clickText(admin.page, "[role=tab]", "Blog");
await admin.page.waitForSelector("#blog-new");
await pause();
await clickText(admin.page, ".blog-intro button", "Add starter articles");
await admin.page.waitForSelector(".blog-list li");
await pause();
await check(admin.page, "blog list desktop");
await screenshot(admin.page, "blog-admin-list-desktop");

const badge = (page, text) => page.waitForFunction((t) => document.querySelector(".blog-edit-head .badge")?.textContent.trim() === t, { timeout: 15000 }, text);
// Publish every draft in the list (the starter articles) in one step. The dialog starts with nothing ticked and
// "One a week", lists the starter articles in their suggested order and says what will happen; "All today" is used
// here so the public checks below can read them.
const drafts = await admin.page.$$eval(".blog-list li .badge", (b) => b.filter((e) => e.textContent.trim() === "Draft").length);
if (drafts < 2) console.log("note: fewer than two drafts in the list, so the Publish drafts dialog was not exercised");
else {
  await admin.page.click("#blog-publish-drafts");
  await admin.page.waitForSelector(".blog-pick li");
  await pause();
  const dialog = () => admin.page.evaluate(() => ({
    rows: document.querySelectorAll(".blog-pick li").length,
    ticked: document.querySelectorAll(".blog-pick input:checked").length,
    titles: [...document.querySelectorAll(".blog-pick li")].map((li) => li.querySelector(".check > span").firstChild.textContent.trim()),
    dates: [...document.querySelectorAll(".blog-pick .caption")].map((e) => e.textContent.replace("·", "").trim()),
    button: document.querySelector("#blog-publish-go").textContent.trim(),
    disabled: document.querySelector("#blog-publish-go").disabled,
    says: document.querySelector(".blog-pick").closest(".stack").querySelector(".cc-affected").innerText,
  }));
  const opened = await dialog();
  // Nothing goes out unless it was chosen.
  if (opened.rows !== drafts || opened.ticked !== 0 || !opened.disabled) problems.push(`publish drafts: opens with ${opened.ticked} of ${opened.rows} ticked, button ${opened.disabled ? "off" : "on"}`);
  await admin.page.click("#blog-pick-all");
  await admin.page.waitForFunction((n) => document.querySelectorAll(".blog-pick input:checked").length === n, {}, drafts);
  const asked = await dialog();
  if (asked.dates[0] !== "today" || new Set(asked.dates).size !== drafts) problems.push(`publish drafts: dates ${asked.dates.slice(0, 4)}`);
  if (asked.button !== `Publish 1 now, schedule ${drafts - 1}` || !asked.says.includes("one every week")) problems.push(`publish drafts: ${asked.button} / ${asked.says}`);
  await check(admin.page, "publish drafts desktop");
  await screenshot(admin.page, "blog-publish-drafts-desktop");
  await admin.page.setViewport(viewports.mobile);
  await pause();
  await check(admin.page, "publish drafts mobile");
  await screenshot(admin.page, "blog-publish-drafts-mobile");
  await admin.page.setViewport(viewports.desktop);
  await pause();
  // The arrows change the order: the second draft moved earlier becomes the one that goes out today.
  await admin.page.click(".blog-pick li:nth-child(2) .blog-pick-move button:first-child");
  await admin.page.waitForFunction((t) => document.querySelector(".blog-pick li .check > span").firstChild.textContent.trim() === t, {}, asked.titles[1]);
  const moved = await dialog();
  if (moved.dates[0] !== "today" || moved.titles[1] !== asked.titles[0]) problems.push(`publish drafts: moving did not reorder (${moved.titles.slice(0, 2)})`);
  // Unticking one takes it out of the count and gives the later ones earlier dates.
  await admin.page.click(".blog-pick li:nth-child(2) input");
  await admin.page.waitForFunction((n) => document.querySelector("#blog-publish-go").textContent.trim() === `Publish 1 now, schedule ${n}`, {}, drafts - 2);
  await admin.page.click("#blog-pick-all");
  await clickText(admin.page, ".choice-pills .pick", "All today");
  await admin.page.waitForFunction((n) => document.querySelector("#blog-publish-go").textContent.trim() === `Publish ${n} posts`, {}, drafts);
  await admin.page.click("#blog-publish-go");
  await toast(admin.page, `${drafts} posts published.`);
  await admin.page.waitForFunction(() => ![...document.querySelectorAll(".blog-list li .badge")].some((e) => e.textContent.trim() === "Draft"));
  if (await admin.page.$("#blog-publish-drafts")) problems.push("publish drafts: still offered with no drafts left");
}
await admin.page.waitForSelector("#blog-new");

// A new post: an empty one is refused with messages under the fields; typed markup must stay text.
const title = `Class 10 maths revision plan ${Date.now() % 100000}`;
await admin.page.click("#blog-new");
await admin.page.waitForSelector("#bp-title");
await admin.page.click("#bp-save");
await admin.page.waitForSelector(".field .error");
await admin.page.type("#bp-title", title);
await admin.page.type("#bp-sum", "A week-by-week revision plan for Class 10 maths: what to practise first, how to use past papers and when to ask a teacher for help.");
await admin.page.$eval("#bp-body", (e, v) => { e.value = v; e.dispatchEvent(new Event("change", { bubbles: true })); },
  `Revision works when it is planned. <script>window.hacked = 1</script>\n\n## Week one\n\n- Algebra\n- **Geometry**\n\n## Week two\n\n1. Past papers\n2. Corrections\n\n## Week three\n\n> Small steps, every day.\n\n[See our classes](${home}/classes) or [a bad link](javascript:alert(1)).`);
await admin.page.type("#bp-key", "class 10 maths, revision, board exams");
await pause();
// Unsaved words are not thrown away: "All posts" asks first, and the other tabs of the page refuse.
await clickText(admin.page, ".blog-edit-head button", "All posts");
await admin.page.waitForSelector("#bp-leave");
await clickText(admin.page, ".form-actions button", "Keep writing");
await clickText(admin.page, "[role=tab]", "Sections");
await pause();
if (!(await admin.page.$("#bp-title")) || (await admin.page.$eval("#bp-title", (e) => e.value)) !== title) problems.push("editor: switching tabs threw the unsaved post away");
if (await admin.page.$(".field .error")) problems.push("editor: the old message stays after the field is filled in");
const icon = await admin.page.$eval(".blog-checks svg", (e) => e.getBoundingClientRect().width);
if (icon > 24) problems.push(`editor: checklist icon is ${icon}px wide`);
await check(admin.page, "blog editor desktop");
await screenshot(admin.page, "blog-admin-editor-desktop");
await admin.page.setViewport(viewports.mobile);
await pause();
await check(admin.page, "blog editor mobile");
await screenshot(admin.page, "blog-admin-editor-mobile");
await admin.page.setViewport(viewports.desktop);

// The search preview follows the title; the preview shows the article as text, never as markup; a page link is one click.
if (!(await admin.page.$eval(".blog-serp-title", (e) => e.textContent)).startsWith(title)) problems.push("editor: search preview does not show the title");
await admin.page.click("#bp-preview");
await admin.page.waitForSelector(".blog-preview blockquote");
const draftView = await admin.page.evaluate(() => ({ scripts: document.querySelectorAll(".blog-preview script").length, h2: document.querySelectorAll(".blog-preview h2").length, hacked: window.hacked }));
if (draftView.scripts || draftView.hacked !== undefined || draftView.h2 !== 3) problems.push(`editor preview: ${JSON.stringify(draftView)}`);
await check(admin.page, "blog editor preview");
await screenshot(admin.page, "blog-admin-preview-desktop");
await clickText(admin.page, ".blog-body-head button", "Write");
await admin.page.waitForSelector("#bp-link option:nth-child(2)");
const linked = await admin.page.$eval("#bp-link", (e) => e.options[1].value);
await admin.page.select("#bp-link", linked);
await admin.page.click("#bp-link-add");
await admin.page.waitForFunction((h) => document.querySelector("#bp-body").value.includes(`](${h})`), {}, linked);

// A date still to come schedules the post instead of publishing it; nobody outside sees it.
await admin.page.$eval("#bp-on", (e) => { e.value = `${new Date().getFullYear() + 1}-01-15T09:00`; e.dispatchEvent(new Event("change", { bubbles: true })); });
await clickText(admin.page, "#bp-publish", "Schedule");
await badge(admin.page, "Scheduled");
const slug = await admin.page.$eval("#bp-slug", (e) => e.value);
const early = await (await browser.createBrowserContext()).newPage();
if ((await early.goto(`${BASE_URL}${home}/blog/${slug}`)).status() !== 404) problems.push("a scheduled post is already public");
await early.close();
// Emptying the date publishes it now.
await admin.page.$eval("#bp-on", (e) => { e.value = ""; e.dispatchEvent(new Event("change", { bubbles: true })); });
await clickText(admin.page, ".form-actions button", "Save changes");
await badge(admin.page, "Published");
for (const e of [...admin.consoleErrors, ...admin.failedRequests]) problems.push(`admin: ${e}`);

// ---------- Signed out ----------
await pause(1000);
const context = await browser.createBrowserContext();
for (const [name, viewport] of Object.entries(viewports)) {
  const page = await context.newPage();
  await page.setViewport(viewport);
  page.on("console", (m) => { if (m.type() === "error" && !/no-such|page=/.test(page.url())) problems.push(`${name} console: ${m.text()}`); });
  page.on("response", (r) => { if (r.status() >= 400 && !/no-such|page=/.test(r.url())) problems.push(`${name}: ${r.url()} HTTP ${r.status()}`); });
  const images = () => page.evaluate(async () => {
    const broken = [];
    for (const i of document.images) { i.loading = "eager"; await i.decode().catch(() => broken.push(i.src)); }
    return broken;
  });
  const expect = (ok, what) => { if (!ok) problems.push(`${name}: ${what}`); };

  // The public pages keep a copy of the site for 30 seconds, so a new post can take that long to show.
  for (let i = 0; i < 9; i++) {
    await page.goto(`${BASE_URL}${home}`, { waitUntil: "networkidle0" });
    if (await page.$(`#blog a[href="${home}/blog/${slug}"]`)) break;
    await pause(5000);
  }
  await page.waitForSelector("#blog .site-post-card");
  expect((await page.$$("#blog .site-post-card")).length === 3, "home should show the three newest posts");
  expect(await page.$(`#blog a[href="${home}/blog/${slug}"]`), "newest post missing from the home page");
  expect(await page.$(`.site-footer a[href="${home}/blog"]`), "no Blog link in the footer");
  await page.$eval("#blog", (e) => e.scrollIntoView());
  await pause(500);
  await screenshot(page, `blog-home-section-${name}`);

  await page.goto(`${BASE_URL}${home}/blog`, { waitUntil: "networkidle0" });
  await page.waitForSelector(".site-post-card");
  (await images()).forEach((src) => problems.push(`list ${name}: broken image ${src}`));
  expect((await page.title()).startsWith("Blog"), "blog list title");
  expect((await page.$eval('link[rel="canonical"]', (l) => l.href)).endsWith(`${home}/blog`), "blog list canonical");
  await check(page, `blog list ${name}`);
  await screenshot(page, `blog-list-${name}`);

  await page.goto(`${BASE_URL}${home}/blog/${slug}`, { waitUntil: "networkidle0" });
  await page.waitForSelector(".site-post-body h2");
  (await images()).forEach((src) => problems.push(`post ${name}: broken image ${src}`));
  const post = await page.evaluate(() => ({
    title: document.title,
    h1: document.querySelectorAll("h1").length,
    day: document.querySelector(".site-post-head time").textContent.trim(),
    description: document.querySelector('meta[name="description"]')?.content,
    canonical: document.querySelector('link[rel="canonical"]')?.href,
    ogType: document.querySelector('meta[property="og:type"]')?.content,
    keywords: document.querySelector('meta[name="keywords"]')?.content,
    types: JSON.parse(document.querySelector('script[type="application/ld+json"]').textContent)["@graph"].map((n) => n["@type"]),
    scripts: document.querySelectorAll(".site-post-body script").length,
    hacked: window.hacked,
    shown: document.querySelector(".site-post-body").innerText.includes("<script>window.hacked = 1</script>"),
    links: [...document.querySelectorAll(".site-post-body a")].map((a) => a.getAttribute("href")),
    lists: document.querySelectorAll(".site-post-body ul li, .site-post-body ol li").length,
    cta: !!document.querySelector("#post-enquiry input[name=post]"),
    contents: [...document.querySelectorAll(".site-post-contents a")].map((a) => a.hash),
    targets: [...document.querySelectorAll(".site-post-contents a")].every((a) => document.getElementById(a.hash.slice(1))?.tagName === "H2"),
    quote: !!document.querySelector(".site-post-body blockquote"),
    topics: [...document.querySelectorAll(".site-post-topics a")].map((a) => a.getAttribute("href")),
    share: document.querySelectorAll(".site-post-share a").length,
    feed: document.querySelector('link[type="application/rss+xml"]')?.getAttribute("href"),
    more: document.querySelectorAll(".site-post-card").length,
  }));
  expect(post.title.startsWith(title), `post title: ${post.title}`);
  expect(post.day === new Intl.DateTimeFormat("en-GB", { timeZone: "Asia/Dubai", day: "numeric", month: "long", year: "numeric" }).format(new Date()), `the date should be the institute's day: ${post.day}`);
  expect(post.h1 === 1, `expected one h1, found ${post.h1}`);
  expect(post.description?.startsWith("A week-by-week"), "post description");
  expect(post.canonical?.endsWith(`${home}/blog/${slug}`), "post canonical");
  expect(post.ogType === "article", "og:type should be article");
  expect(post.keywords?.includes("class 10 maths"), "keywords");
  expect(post.types.includes("BlogPosting") && post.types.includes("BreadcrumbList"), `structured data: ${post.types}`);
  expect(post.scripts === 0 && post.hacked === undefined && post.shown, "typed markup must be shown as text");
  expect(post.links.length === 2 && post.links[0] === `${home}/classes` && post.links[1] === linked, `links: ${post.links}`);
  expect(post.contents.join() === "#s-week-one,#s-week-two,#s-week-three" && post.targets, `contents list: ${post.contents}`);
  expect(post.quote, "quote not shown");
  expect(post.topics.includes(`${home}/blog/topic/class-10-maths`), `topic links: ${post.topics}`);
  expect(post.share === 3, "share links");
  expect(post.feed?.endsWith(`${home}/blog/feed.xml`), "feed link");
  expect(post.lists === 4, `list items: ${post.lists}`);
  expect(post.cta, "no call to action under the post");
  const related = await page.$$eval(".site-post-related a", (links) => links.map((a) => a.textContent.trim()));
  expect(related.length > 0 && related.every((t) => t.startsWith("Class 10 ")), `related classes: ${related}`);
  expect(post.more === 3, `keep reading should show three posts, found ${post.more}`);
  await check(page, `post ${name}`);
  await screenshot(page, `blog-post-${name}`);

  // The topic page lists the post; unknown topics and pages past the end are "not found".
  await page.goto(`${BASE_URL}${home}/blog/topic/class-10-maths`, { waitUntil: "networkidle0" });
  await page.waitForSelector(".site-post-card");
  expect(await page.$(`.site-post-card a[href="${home}/blog/${slug}"]`), "post missing from its topic page");
  expect((await page.$eval("h1", (h) => h.textContent.trim())) === "Class 10 maths", "topic heading");
  expect(await page.$('.site-blog-topics a[aria-current="page"]'), "current topic not marked");
  await check(page, `topic ${name}`);
  await screenshot(page, `blog-topic-${name}`);
  expect((await page.goto(`${BASE_URL}${home}/blog/topic/no-such-topic`)).status() === 404, "unknown topic should be 404");
  expect((await page.goto(`${BASE_URL}${home}/blog?page=9`)).status() === 404, "a page past the end should be 404");

  if (name === "desktop") {
    // The form under the post: sent without leaving the page, and counted for this post in the admin's list.
    await page.goto(`${BASE_URL}${home}/blog/${slug}`, { waitUntil: "networkidle0" });
    await page.type("#post-enquiry [name=studentName]", "Demo Reader (fictional)");
    await page.type("#post-enquiry [name=phone]", `+91 9${Date.now() % 1000000000}`.padEnd(14, "0"));
    await page.click("#post-enquiry .bm-modal-submit");
    await page.waitForSelector("#post-enquiry .bm-call-success:not([hidden])", { timeout: 15000 });
    await screenshot(page, "blog-post-enquiry-sent");
    const feed = await (await fetch(`${BASE_URL}${home}/blog/feed.xml`)).text();
    expect(feed.includes(`${home}/blog/${slug}</link>`), "post missing from the feed");
  }

  const missing = await page.goto(`${BASE_URL}${home}/blog/no-such-post`, { waitUntil: "networkidle0" });
  expect(missing.status() === 404, `unknown post answered ${missing.status()}`);
  expect(!(await page.$(".site-post-card")) && (await page.evaluate(() => document.body.innerText)).includes("could not find"), "an unknown post should say so, not list the blog");
  // A page number that is not one must not break the page: other pages ignore it, the blog list says "not found".
  expect((await page.goto(`${BASE_URL}${home}?page=abc`)).status() === 200, "?page=abc broke the home page");
  for (const bad of ["abc", "0", "-1", "1x"]) {
    const answer = await page.goto(`${BASE_URL}${home}/blog?page=${bad}`);
    expect(answer.status() === 404, `/blog?page=${bad} answered ${answer.status()}`);
  }
  if (name === "desktop") {
    const sitemap = await (await fetch(`${BASE_URL}/sitemap.xml`)).text();
    expect(sitemap.includes(`${home}/blog/${slug}</loc>`) && sitemap.includes("<lastmod>"), "post missing from the sitemap");
    // For AI assistants: the guide lists the post, robots lets it be read, and a post that answers questions in
    // its headings carries them as question-and-answer data that matches what the page shows.
    const guide = await fetch(`${BASE_URL}/llms.txt`);
    const guideText = await guide.text();
    expect(guide.status === 200 && guideText.startsWith("# ") && guideText.includes("## Articles") && guideText.includes(`${home}/blog/${slug})`), "llms.txt should list the post");
    expect(guide.headers.get("cache-control")?.includes("max-age"), "llms.txt should be cacheable for a short while");
    expect((await (await fetch(`${BASE_URL}/robots.txt`)).text()).includes("Allow: /llms.txt"), "robots.txt should allow llms.txt");
    await page.goto(`${BASE_URL}${home}/blog/online-tuition-questions-parents-ask`, { waitUntil: "networkidle0" });
    const faq = await page.evaluate(() => {
      const node = JSON.parse(document.querySelector('script[type="application/ld+json"]').textContent)["@graph"].find((n) => n["@type"] === "FAQPage");
      const shown = document.querySelector(".site-post-body").innerText.replace(/\s+/g, " ");
      return node && { count: node.mainEntity.length, shown: node.mainEntity.every((q) => shown.includes(q.name) && q.acceptedAnswer.text.length > 20 && shown.includes(q.acceptedAnswer.text.slice(0, 60))) };
    });
    expect(faq?.count === 10 && faq.shown, `question data: ${JSON.stringify(faq)}`);
    // An article that only asks a question or two along the way is not described as a list of questions.
    await page.goto(`${BASE_URL}${home}/blog/questions-to-ask-before-choosing-a-tutor`, { waitUntil: "networkidle0" });
    expect(!(await page.$eval('script[type="application/ld+json"]', (e) => e.textContent)).includes("FAQPage"), "an ordinary article should carry no question data");
    await page.goto(`${BASE_URL}${home}/blog/online-tuition-questions-parents-ask`, { waitUntil: "networkidle0" });
    await check(page, "questions post");
    await screenshot(page, "blog-post-questions");
  }
  await page.close();
}

// ---------- Clean up the post this run wrote; unpublishing must take it off the site ----------
await clickText(admin.page, ".form-actions button", "Unpublish");
await badge(admin.page, "Draft");
await pause(31000); // the public pages keep a copy for 30 seconds
const gone = await (await context.newPage()).goto(`${BASE_URL}${home}/blog/${slug}`);
if (gone.status() !== 404) problems.push(`unpublished post still answers ${gone.status()}`);
await clickText(admin.page, ".blog-edit-head button", "All posts");
await admin.page.waitForSelector(".blog-list li");
const row = await admin.page.evaluate((t) => [...document.querySelectorAll(".blog-list li")].find((li) => li.textContent.includes(t)).textContent, title);
if (!row.includes("1 enquiry")) problems.push(`the post's enquiry is not counted: ${row.replace(/\s+/g, " ")}`);
await screenshot(admin.page, "blog-admin-list-enquiries");
await admin.page.evaluate((t) => [...document.querySelectorAll(".blog-list li")].find((li) => li.textContent.includes(t)).querySelector(".danger-text").click(), title);
await clickText(admin.page, ".btn-danger", "Delete post");
await toast(admin.page, "Post deleted.");
if (switchedOn) await setEnquiryForm(false);

await browser.close();
if (problems.length) { console.error(problems.join("\n")); process.exit(1); }
console.log("website blog: ok");
