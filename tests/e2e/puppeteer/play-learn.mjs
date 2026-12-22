// Play & learn (2026-12-22) in a real browser. A throw-away student, question and prize are created through the API
// with fictional data. As the student: games are locked until something was studied, a brain question is answered wrong
// and then right, the day's Sudoku and word search are solved through the screen, a word is guessed, a chess move is
// played and answered, and a prize is asked for. As the admin: the request is marked given, a question is added through
// the form and the rules are saved. As a teacher: only Questions and Students show. Every screen is opened at 1440 and
// 375 without sideways overflow. Fails on console errors or failed requests.
import { BASE_URL, launch, newPage, signIn, users, viewports, screenshot, demoPassword } from "./browser.mjs";

const API = process.env.API_BASE_URL ?? "http://localhost:5080";
const tag = Math.random().toString(36).slice(2, 8);
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
let failed = 0;
const check = (name, ok, detail = "") => { console.log(`${ok ? "PASS" : "FAIL"}  ${name}${ok || !detail ? "" : ` — ${detail}`}`); if (!ok) failed++; };

async function call(token, path, method = "GET", body) {
  const r = await fetch(`${API}/api/v1/${path}`, { method, headers: { "content-type": "application/json", ...(token ? { authorization: `Bearer ${token}` } : {}) },
    body: body ? JSON.stringify(body) : undefined });
  if (!r.ok) throw new Error(`${method} ${path} → ${r.status} ${await r.text()}`);
  return r.status === 204 ? null : r.json();
}
const login = async (email, password) => (await call(null, "auth/login", "POST", { email, password, clientName: "e2e" })).accessToken;

const admin = await login(users.admin, demoPassword());
const rulesBefore = await call(admin, "play/manage/settings");
await call(admin, "play/manage/settings", "PUT", { enabled: true, dailyMinutes: 30, studyFirst: true, leaderboard: true });
const email = `play-${tag}@horizon.example.test`;
const password = `Player-${tag}-1`;
const made = await call(admin, "students", "POST", { fullName: `Player ${tag} (Demo Student)`, email, studentCode: `PL-${tag}`, schoolName: "Fictional Public School", timeZoneId: "Asia/Dubai" });
await call(await login(email, made.temporaryPassword), "me/password", "POST", { currentPassword: made.temporaryPassword, newPassword: password });
const puzzle = (await call(admin, "play/manage/puzzles", "POST", { kind: "Teaser", title: `Apples ${tag}`, body: "A basket holds 12 apples. Four children take 2 each.", level: "Everyone", stars: 2,
  hint: "Count what was taken first.", isPublished: true, questions: [{ prompt: "How many apples are left?", kind: "Number", options: [], answer: "4", explanation: "4 × 2 = 8 taken, 12 − 8 = 4." }] })).id;
const prize = (await call(admin, "play/manage/prizes", "POST", { name: `Pencil ${tag}`, description: "From the office", stars: 2, isActive: true })).id;
let added = null;

async function signInAs(page, who, pass) {
  await page.goto(`${BASE_URL}/login`, { waitUntil: "networkidle0" });
  await page.type("input[type=email], #email", who);
  await page.type("input[type=password]", pass);
  await Promise.all([page.waitForNavigation({ waitUntil: "networkidle0" }), page.click("button[type=submit]")]);
}
const open = async (page, path) => { await page.goto(`${BASE_URL}${path}`, { waitUntil: "networkidle0" }); await wait(700); };
const overflow = (page) => page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
const h1 = (page) => page.evaluate(() => document.querySelector("main h1, h1")?.textContent?.trim() ?? "");
const text = (page) => page.evaluate(() => document.body.innerText);
const clickText = async (page, selector, label, pause = 700) => {
  const done = await page.evaluate((s, l) => { const b = [...document.querySelectorAll(s)].find((x) => x.textContent.trim().startsWith(l) && !x.disabled); b?.click(); return !!b; }, selector, label);
  await wait(pause);
  return done;
};
const clickNth = async (page, selector, n, pause = 120) => { await page.evaluate((s, i) => document.querySelectorAll(s)[i]?.click(), selector, n); await wait(pause); };
async function setInput(page, selector, value) {
  await page.$eval(selector, (el) => { el.focus(); el.select?.(); });
  await page.keyboard.press("Backspace");
  await page.type(selector, String(value));
  await page.keyboard.press("Tab");
  await wait(250);
}

// Solves a Sudoku given as 81 digits (0 = empty); the day's puzzle has one solution.
function solve(g) {
  const i = g.indexOf(0);
  if (i < 0) return true;
  const r = Math.floor(i / 9), c = i % 9;
  for (let d = 1; d <= 9; d++) {
    let ok = true;
    for (let k = 0; k < 9 && ok; k++) ok = g[r * 9 + k] !== d && g[k * 9 + c] !== d && g[(Math.floor(r / 3) * 3 + Math.floor(k / 3)) * 9 + Math.floor(c / 3) * 3 + (k % 3)] !== d;
    if (!ok) continue;
    g[i] = d;
    if (solve(g)) return true;
    g[i] = 0;
  }
  return false;
}

// Finds where a word lies in the letter grid: [r1, c1, r2, c2].
function find(rows, word) {
  const n = rows.length;
  for (let r = 0; r < n; r++) for (let c = 0; c < n; c++) for (const [dr, dc] of [[0, 1], [1, 0], [1, 1], [1, -1], [0, -1], [-1, 0], [-1, -1], [-1, 1]]) {
    const r2 = r + dr * (word.length - 1), c2 = c + dc * (word.length - 1);
    if (r2 < 0 || c2 < 0 || r2 >= n || c2 >= n) continue;
    let hit = true;
    for (let i = 0; i < word.length && hit; i++) hit = rows[r + dr * i][c + dc * i] === word[i];
    if (hit) return [r, c, r2, c2];
  }
  return null;
}

const studentPages = ["/play", "/play/brain?kind=Teaser", `/play/brain/${puzzle}`, "/play/sudoku?level=1", "/play/word-search?level=1", "/play/word-guess?level=1", "/play/chess?level=1", "/play/prizes"];
const browser = await launch();
try {
  const problems = [];
  // ---------- Student, desktop ----------
  {
    const { page, consoleErrors, failedRequests } = await newPage(browser, viewports.desktop);
    await signInAs(page, email, password);
    check("the student's menu has Play & learn", await page.evaluate(() => [...document.querySelectorAll("nav a")].some((a) => a.getAttribute("href") === "/play")));
    await open(page, "/play");
    check("hub opens", (await h1(page)) === "Play & learn" && (await text(page)).includes("Brain questions"));
    await screenshot(page, "play-hub-empty-desktop");

    await open(page, "/play/sudoku?level=1");
    check("games are locked before any study today", (await text(page)).includes("Games are locked for now"));
    await screenshot(page, "play-locked-desktop");

    await open(page, "/play/brain?kind=Teaser");
    check("brain list shows the centre's question and the starter set", (await text(page)).includes(`Apples ${tag}`) && (await text(page)).includes("The boat and the river"));
    await screenshot(page, "play-brain-desktop");

    await open(page, `/play/brain/${puzzle}`);
    check("the answer is not on the page before solving", !(await page.content()).includes("12 − 8 = 4"));
    await setInput(page, "#qa0", "9");
    await clickText(page, "button", "Check my answer", 1000);
    check("a wrong answer says so", (await text(page)).includes("Not right yet"));
    await setInput(page, "#qa0", "4");
    await clickText(page, "button", "Check my answer", 1200);
    const solvedText = await text(page);
    check("the right answer earns the stars and shows the working", solvedText.includes("Answer: 4") && solvedText.includes("12 − 8 = 4"), solvedText.slice(0, 300));
    await screenshot(page, "play-puzzle-solved-desktop");

    // Sudoku through the screen: choose a square, press a number.
    await open(page, "/play/sudoku?level=1");
    check("games open after solving a brain question", (await page.$(".sudoku")) !== null);
    const givens = await page.$$eval(".sudoku button", (bs) => bs.map((b) => Number(b.textContent.trim() || 0)));
    const full = [...givens];
    check("the Sudoku has 81 squares and can be solved", givens.length === 81 && solve(full));
    await screenshot(page, "play-sudoku-desktop");
    for (let i = 0; i < 81; i++) {
      if (givens[i] !== 0) continue;
      await clickNth(page, ".sudoku button", i);
      await clickNth(page, ".numpad button", full[i] - 1);
    }
    await wait(400);
    await clickText(page, "button", "Check my grid", 1500);
    check("the solved Sudoku is accepted", (await text(page)).includes("Solved today"), (await text(page)).slice(0, 300));
    await screenshot(page, "play-sudoku-solved-desktop");

    // Word search: first letter, then last letter of each word.
    await open(page, "/play/word-search?level=1");
    const size = Math.sqrt(await page.$$eval(".wordgrid button", (b) => b.length));
    const letters = await page.$$eval(".wordgrid button", (bs) => bs.map((b) => b.textContent.trim()));
    const rows = Array.from({ length: size }, (_, r) => letters.slice(r * size, (r + 1) * size).join(""));
    const words = await page.$$eval(".wordlist li", (ls) => ls.map((l) => l.firstChild.textContent.trim()));
    await screenshot(page, "play-word-search-desktop");
    let located = 0;
    for (const w of words) {
      const at = find(rows, w);
      if (!at) continue;
      located++;
      await clickNth(page, ".wordgrid button", at[0] * size + at[1], 250);
      await clickNth(page, ".wordgrid button", at[2] * size + at[3], 700);
    }
    await wait(1200);
    check("every word is in the grid", located === words.length && words.length === 6, `${located} of ${words.length}`);
    check("the finished word search is accepted", (await text(page)).includes("Finished today"), (await text(page)).slice(0, 300));
    await screenshot(page, "play-word-search-done-desktop");

    // Guess the word: one guess gets a marked row; the word itself stays hidden.
    await open(page, "/play/word-guess?level=1");
    await page.type("#gw", "BOOK");
    await wait(500);
    await clickText(page, "button[type=submit]", "Guess", 1200);
    const marked = await page.$$eval(".guess-row:first-child .guess-tile", (ts) => ts.filter((t) => /absent|present|correct/.test(t.className)).length);
    check("a guess is marked letter by letter", marked === 4, `${marked} tiles`);
    await screenshot(page, "play-word-guess-desktop");

    // Chess: e2 to e4, then the computer answers.
    await open(page, "/play/chess?level=1");
    check("the chess board has 64 squares", (await page.$$eval(".chess button", (b) => b.length)) === 64);
    await clickNth(page, ".chess button", 52, 500);
    check("legal squares are shown for the chosen piece", (await page.$$eval(".chess button.target", (b) => b.length)) === 2);
    await clickNth(page, ".chess button", 36, 2000);
    const board = await page.$$eval(".chess button", (bs) => bs.map((b) => b.className));
    check("the move is played and the computer answers", / w /.test(` ${board[36]} `) && board.slice(0, 16).filter((c) => / b /.test(` ${c} `)).length < 16 && (await text(page)).includes("Move 2"), (await text(page)).slice(0, 200));
    await screenshot(page, "play-chess-desktop");

    // Stars: 2 (question) + 1 (Sudoku, easy) + 1 (word search, easy). Ask for the 2-star prize.
    await open(page, "/play");
    const hub = await text(page);
    check("the hub counts 4 stars and a first badge", /Stars\s*4/.test(hub) && hub.includes("First star"), hub.slice(0, 300));
    await screenshot(page, "play-hub-desktop");
    await open(page, "/play/prizes");
    await clickText(page, "button", "Ask for it");
    await clickText(page, ".modal button", "Ask for it", 1200);
    const shop = await text(page);
    check("the prize is asked for and the stars are set aside", shop.includes("Asked for") && shop.includes(`Pencil ${tag}`), shop.slice(0, 400));
    await screenshot(page, "play-prizes-desktop");
    for (const path of studentPages) {
      await open(page, path);
      const over = await overflow(page);
      check(`student ${path} fits 1440`, over <= 0, `overflow ${over}px`);
    }
    for (const path of ["/play/manage", "/admin/students", "/hr/expenses"]) {
      await open(page, path);
      check(`student is refused ${path}`, !(await text(page)).includes("Add question") && !["Students", "Expenses"].includes(await h1(page)));
    }
    problems.push(...consoleErrors, ...failedRequests.filter((f) => !f.includes("/play/manage") && !f.includes("/admin/students") && !f.includes("/hr/expenses")));
    await page.close();
  }

  // ---------- Student, phone ----------
  {
    const { page, consoleErrors, failedRequests } = await newPage(browser, viewports.mobile);
    await signInAs(page, email, password);
    for (const path of studentPages) {
      await open(page, path);
      const over = await overflow(page);
      check(`student ${path} fits 375`, over <= 0, `overflow ${over}px`);
      await screenshot(page, `play${path.replace("/play", "").replace(/\/[0-9a-f-]{36}/, "-puzzle").replace(/\?.*/, "").replaceAll("/", "-") || "-hub"}-mobile`);
    }
    await open(page, "/play/chess?level=1");
    const square = await page.$eval(".chess button", (b) => b.getBoundingClientRect().width);
    check("chess squares are large enough to tap on a phone", square >= 36, `${Math.round(square)}px`);
    problems.push(...consoleErrors, ...failedRequests);
    await page.close();
  }

  // ---------- Admin ----------
  for (const [name, viewport] of [["desktop", viewports.desktop], ["mobile", viewports.mobile]]) {
    const { page, consoleErrors, failedRequests } = await newPage(browser, viewport);
    await signIn(page, users.admin);
    await open(page, "/play/manage");
    check(`admin Play & learn opens (${name})`, (await h1(page)) === "Play & learn" && (await text(page)).includes(`Apples ${tag}`));
    check(`admin sees four sections (${name})`, (await page.$$eval("[role=tab]", (t) => t.map((x) => x.textContent.trim().replace(/\s*\(\d+\)/, "")).join("|"))) === "Questions|Students|Prizes|Rules");
    check(`admin questions fit (${name})`, (await overflow(page)) <= 0, `overflow ${await overflow(page)}px`);
    await screenshot(page, `play-manage-questions-${name}`);
    if (name === "desktop") {
      check("the menu has Play & learn under Learning", await page.evaluate(() => [...document.querySelectorAll("nav a")].some((a) => a.getAttribute("href") === "/play/manage")));
      // Add a question through the form.
      await clickText(page, "button", "Add question");
      await setInput(page, "#pq-t", `Coins ${tag}`);
      await setInput(page, "#pq-b", "Three coins are tossed once.");
      await setInput(page, "#pq-q0", "How many different results are possible?");
      await setInput(page, "#pq-a0", "8");
      await screenshot(page, "play-manage-add-question-desktop");
      await clickText(page, ".modal .form-actions button", "Add question", 1500);
      check("a question is added through the form", (await text(page)).includes(`Coins ${tag}`));
      added = (await call(admin, "play/manage/puzzles")).find((p) => p.title === `Coins ${tag}`)?.id ?? null;

      await clickText(page, "[role=tab]", "Students", 1200);
      check("the students tab shows the player's stars", (await text(page)).includes(`Player ${tag}`));
      await screenshot(page, "play-manage-students-desktop");

      await open(page, "/play/manage?tab=prizes");
      check("the prize request is waiting", (await text(page)).includes(`Player ${tag}`) && (await text(page)).includes(`Pencil ${tag}`));
      await screenshot(page, "play-manage-prizes-desktop");
      await clickText(page, "button", "Given", 1500);
      check("the request is answered and leaves the list", (await text(page)).includes("No student is waiting") || !(await text(page)).includes(`Player ${tag} (Demo Student) asks`));

      await clickText(page, "[role=tab]", "Rules", 1200);
      await setInput(page, "#pr-min", "45");
      await clickText(page, "button", "Save rules", 1200);
      check("the rules are saved", (await call(admin, "play/manage/settings")).dailyMinutes === 45);
      await screenshot(page, "play-manage-rules-desktop");
    } else {
      for (const tab of ["Students", "Prizes", "Rules"]) {
        await clickText(page, "[role=tab]", tab, 1200);
        check(`admin ${tab} fits 375`, (await overflow(page)) <= 0, `overflow ${await overflow(page)}px`);
        await screenshot(page, `play-manage-${tab.toLowerCase()}-mobile`);
      }
      await clickText(page, "[role=tab]", "Questions", 1000);
      await clickText(page, "button", "Add question");
      check("the question form fits 375", (await overflow(page)) <= 0, `overflow ${await overflow(page)}px`);
      await screenshot(page, "play-manage-add-question-mobile");
    }
    problems.push(...consoleErrors, ...failedRequests);
    await page.close();
  }

  // ---------- Teacher ----------
  {
    const { page, consoleErrors, failedRequests } = await newPage(browser, viewports.desktop);
    await signIn(page, users.teacher);
    await open(page, "/play/manage");
    check("a teacher sees Questions and Students only", (await page.$$eval("[role=tab]", (t) => t.map((x) => x.textContent.trim()).join("|"))) === "Questions|Students");
    check("a teacher can add questions but not edit the admin's", (await text(page)).includes("Add question") &&
      await page.evaluate((t) => { const row = [...document.querySelectorAll("tbody tr")].find((r) => r.textContent.includes(t)); return !!row && !row.querySelector("button"); }, `Apples ${tag}`));
    await open(page, "/play/manage?tab=rules");
    check("a teacher cannot open the rules", !(await text(page)).includes("Save rules"));
    await open(page, "/play");
    check("a teacher has no games", !(await text(page)).includes("Brain questions"));
    problems.push(...consoleErrors, ...failedRequests.filter((f) => !f.endsWith("/play — HTTP 403") && !f.includes("/play — HTTP 40")));
    await page.close();
  }

  // The public website's stylesheet turns on cross-page view transitions for every page; Chrome reports a skipped
  // transition in a headless tab as an error although nothing is wrong on the page.
  const unexplained = problems.filter((p) => !p.includes("ViewTransition"));
  check("no console errors or failed requests", unexplained.length === 0, unexplained.join(" | "));
} finally {
  await browser.close();
  // Leave nothing behind: the student goes first (their stars and request go with them), then the question and prize.
  for (const [path, method, body] of [[`students/${made.id}`, "DELETE"], [`play/manage/puzzles/${puzzle}`, "DELETE"], ...(added ? [[`play/manage/puzzles/${added}`, "DELETE"]] : []),
    [`play/manage/prizes/${prize}`, "DELETE"], ["play/manage/settings", "PUT", rulesBefore]])
    await call(admin, path, method, body).catch((e) => console.log(`INFO  cleanup: ${e.message}`));
}
process.exit(failed ? 1 : 0);
