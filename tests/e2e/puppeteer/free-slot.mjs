// "This time is free now" (owner request 2026-12-26), in a real browser on local fictional data:
//  1. the admin cancels a student's class on the student's page: the teacher's other classes of that day are offered for
//     the free time; one that is too long to fit says so; "Move to …" moves a class, and the time it left is offered next;
//  2. a student asks to reschedule; the teacher accepts on Class change requests and is offered the freed time for her
//     other class of that day, in her own time (India).
import assert from 'node:assert/strict';
import fs from 'node:fs';
import { launch, newPage, signIn, users, viewports, demoPassword, BASE_URL, SCREENSHOT_DIR } from './browser.mjs';

const API = process.env.API_BASE_URL ?? 'http://localhost:5080/api/v1';
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
const iso = (d) => d.toISOString().slice(0, 10);
const axeSource = fs.readFileSync(new URL('../node_modules/axe-core/axe.min.js', import.meta.url), 'utf8');
const axe = async (page, label, context) => {
  await page.evaluate(axeSource);
  const found = await page.evaluate(async (ctx) => (await window.axe.run(ctx, { runOnly: ['wcag2a', 'wcag2aa', 'wcag21aa'] })).violations
    .filter((v) => v.impact === 'serious' || v.impact === 'critical').map((v) => `${v.id}: ${v.help} (${v.nodes.map((n) => n.target.join(' ')).slice(0, 3).join(' | ')})`), context);
  assert.deepEqual(found, [], `accessibility: ${label}`);
  console.log(`axe ok: ${label}`);
};

const loginWith = async (email, password) => {
  const r = await fetch(`${API}/auth/login`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ email, password, deviceName: 'e2e' }) });
  assert.ok(r.ok, `sign-in: HTTP ${r.status}`);
  return (await r.json()).accessToken;
};
const headers = (token) => ({ 'content-type': 'application/json', authorization: `Bearer ${token}` });
const h = headers(await loginWith(users.admin, demoPassword()));
const get = async (path) => (await fetch(`${API}/${path}`, { headers: h })).json();
const post = async (path, body, hh = h) => { const r = await fetch(`${API}/${path}`, { method: 'POST', headers: hh, body: JSON.stringify(body) }); assert.ok(r.ok, `${path}: HTTP ${r.status} ${await r.clone().text()}`); return r.json().catch(() => ({})); };

// The free-time dialog and its rows (the row of a class is found by its title).
const dialog = (page) => page.waitForFunction(() => [...document.querySelectorAll('.modal')].some((m) => /This time is free now/.test(m.innerText)), { timeout: 20000 });
const dialogText = (page) => page.evaluate(() => [...document.querySelectorAll('.modal')].find((m) => /This time is free now/.test(m.innerText))?.innerText.replace(/\s+/g, ' ') ?? '');
const waitDialogText = (page, re) => page.waitForFunction((src) => new RegExp(src).test([...document.querySelectorAll('.modal')].find((m) => /This time is free now/.test(m.innerText))?.innerText.replace(/\s+/g, ' ') ?? ''), { timeout: 20000 }, re.source);
const row = (page, title) => page.evaluate((t) => { const r = [...document.querySelectorAll('.fs-list .sc-row')].find((x) => x.innerText.includes(t)); return r ? { text: r.innerText.replace(/\s+/g, ' '), button: r.querySelector('button')?.innerText.replace(/\s+/g, ' ') ?? null } : null; }, title);
// Buttons are off while a move is being saved and the day reloaded: tap when the row's button is ready.
const move = async (page, title) => {
  await page.waitForFunction((t) => { const b = [...document.querySelectorAll('.fs-list .sc-row')].find((x) => x.innerText.includes(t))?.querySelector('button'); return b && !b.disabled; }, { timeout: 20000 }, title);
  await page.evaluate((t) => [...document.querySelectorAll('.fs-list .sc-row')].find((x) => x.innerText.includes(t)).querySelector('button').click(), title);
};
const startOf = async (id) => (await get(`sessions/${id}`)).startUtc.slice(0, 16);

// Three fictional students with hours and three Chemistry classes with the same teacher on one day (admin's time, UAE):
// 01:10–02:10, 02:20–03:20 and 03:30–05:00.
const tag = Math.random().toString(36).slice(2, 8);
const subjects = await get('academics/subjects');
const chemistry = subjects.find((s) => s.name === 'Chemistry' && s.teachers.length === 1 && /Priya/.test(s.teachers[0].name));
assert.ok(chemistry, 'demo subject with one teacher');
const people = [];
for (const name of ['Ana', 'Ben', 'Cyd', 'Dee', 'Eli']) {
  const first = `${name}${tag}`;
  const email = `free-${name.toLowerCase()}-${tag}@horizon.example.test`;
  const s = await post('students', { fullName: `${first} Free (Demo Student)`, email, studentCode: `FS-${name[0]}${tag}`, timeZoneId: 'Asia/Dubai' });
  await post(`students/${s.id}/packages`, { hours: 10, price: 5000 });
  people.push({ id: s.id, first, email, temporaryPassword: s.temporaryPassword });
}
const [ana, ben, cyd, dee, eli] = people;
const base = new Date(Date.now() + 864e5 * (30 + Math.floor(Math.random() * 15)));
const day = iso(base), nextDay = iso(new Date(base.getTime() + 864e5));
const prevUtc = iso(new Date(base.getTime() - 864e5)); // 01:10 UAE time is 21:10 UTC the day before
const day2 = iso(new Date(base.getTime() + 864e5 * 4));
const item = (subject, p, date, time, minutes) => ({ title: `${subject.name} · ${p.first}`, sessionType: 'OneToOne', teacherId: subject.teachers[0].id, subjectId: subject.id,
  studentIds: [p.id], timeZoneId: 'Asia/Dubai', localDate: date, localStartTime: time, durationMinutes: minutes, deliveryMode: 'InPerson' });
const book = async (p, time, minutes) => (await post('sessions/batch', { items: [item(chemistry, p, day, time, minutes)] })).sessionIds[0];
const anaClass = await book(ana, '01:10:00', 60);
const benClass = await book(ben, '02:20:00', 60);
const cydClass = await book(cyd, '03:30:00', 90);

const browser = await launch();
try {
  // ---- 1. Admin cancels the 1:10 class: the 2:20 class can take its place, the 1½-hour one cannot ----
  const { page, consoleErrors, failedRequests } = await newPage(browser, viewports.desktop);
  await signIn(page, users.admin);
  await page.goto(`${BASE_URL}/students/${ana.id}`, { waitUntil: 'networkidle0' });
  await page.waitForFunction(() => document.querySelectorAll('#classes .sc-row').length === 1);
  await page.$eval('#classes .sc-cancel', (b) => b.click());
  await page.waitForSelector('#sc-note');
  await page.type('#sc-note', 'Not attending (test)');
  await page.waitForFunction(() => !document.querySelector('.modal .btn-danger').disabled);
  await page.click('.modal .btn-danger');
  await dialog(page);
  await waitDialogText(page, /Priya Nair is free on \w+ \d+ \w+, 1:10 AM–2:10 AM\./);
  const benRow = await row(page, ben.first), cydRow = await row(page, cyd.first);
  console.log('offered:', benRow, cydRow);
  assert.match(benRow.text, new RegExp(`2:20 AM–3:20 AM 60 min ${ben.first} Free \\(Demo Student\\) Chemistry · ${ben.first}`), 'the student is named, then the class');
  assert.match(benRow.button, /^Move to 1:10 AM/);
  assert.match(cydRow.text, /Too long to fit in this time/);
  assert.equal(await page.evaluate(() => document.activeElement?.closest('.modal') !== null && document.activeElement !== document.body), true, 'the keyboard is inside the dialog');
  assert.equal(cydRow.button, null, 'a class that does not fit has no Move button');
  await page.screenshot({ path: `${SCREENSHOT_DIR}/free-slot-desktop.png` });
  await axe(page, 'Free time dialog', '.modal');
  for (const [label, vp] of [['tablet', viewports.tablet], ['mobile', viewports.mobile]]) {
    await page.setViewport(vp); await wait(500);
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, `no sideways scroll at ${label}`);
    const inside = await page.evaluate(() => { const m = [...document.querySelectorAll('.modal')].find((x) => /This time is free now/.test(x.innerText)).getBoundingClientRect();
      return [...document.querySelectorAll('.fs-list button')].every((b) => { const r = b.getBoundingClientRect(); return r.left >= m.left && r.right <= m.right + 1 && r.height >= 36; }); });
    assert.equal(inside, true, `Move buttons fit the dialog at ${label}`);
    await page.screenshot({ path: `${SCREENSHOT_DIR}/free-slot-${label}.png` });
  }
  await page.setViewport(viewports.desktop); await wait(300);

  await move(page, ben.first);
  // The time that class left (2:20) is offered next; now the 1½-hour class fits (nothing follows it but itself).
  await waitDialogText(page, /Priya Nair is free on \w+ \d+ \w+, 2:20 AM–3:20 AM\./);
  assert.equal(await startOf(benClass), `${prevUtc}T21:10`, 'the 2:20 class now starts at 1:10 UAE time');
  assert.match((await row(page, cyd.first)).button, /^Move to 2:20 AM/);
  await move(page, cyd.first);
  // The 1½-hour class now runs 2:20–3:50, so the time it left (3:30–5:00) is partly its own: nothing more is offered.
  await page.waitForFunction(() => ![...document.querySelectorAll('.modal')].some((m) => /This time is free now/.test(m.innerText)), { timeout: 20000 });
  assert.equal(await startOf(cydClass), `${prevUtc}T22:20`, 'the 3:30 class now starts at 2:20 UAE time');
  const cydAfter = await get(`sessions/${cydClass}`);
  assert.equal((new Date(cydAfter.endUtc) - new Date(cydAfter.startUtc)) / 6e4, 90, 'a moved class keeps its length');
  // The cancelled class is gone from the student's list; the moved class kept its own time zone and its history says why.
  assert.equal(cydAfter.timeZoneId, 'Asia/Dubai');
  assert.ok((await get(`sessions/${cydClass}/history`)).some((x) => x.reason === 'Moved into a time that became free'), 'history of the moved class');
  await page.waitForFunction(() => document.querySelectorAll('#classes .sc-row').length === 0);
  assert.deepEqual(consoleErrors, [], 'console errors (admin)');
  assert.deepEqual(failedRequests.filter((r) => !r.includes('/files/download')), [], 'failed requests (admin)');

  // ---- 1b. A whole weekly plan is cancelled on the class page: a weekly class can take the time for the later weeks too.
  //          Its student is busy at that time in the first week (said before the move: "Move anyway"). ----
  const physics = subjects.find((x) => x.name === 'Physics' && x.teachers.length === 1 && /Daniel/.test(x.teachers[0].name));
  const weekly = { frequency: 'Weekly', interval: 1, days: ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'][new Date(`${day2}T00:00:00Z`).getUTCDay()], endDate: iso(new Date(new Date(`${day2}T00:00:00Z`).getTime() + 864e5 * 7)) };
  const eliClasses = (await post('sessions/batch', { items: [{ ...item(chemistry, eli, day2, '01:10:00', 60), recurrence: weekly }] })).sessionIds;
  const deeClasses = (await post('sessions/batch', { items: [{ ...item(chemistry, dee, day2, '02:20:00', 60), recurrence: weekly }] })).sessionIds;
  await post('sessions/batch', { items: [item(physics, dee, day2, '01:10:00', 60)] });
  assert.equal(eliClasses.length, 2); assert.equal(deeClasses.length, 2);
  const first2 = (await Promise.all(eliClasses.map(async (id) => ({ id, at: await startOf(id) })))).sort((a, b) => a.at.localeCompare(b.at))[0].id;
  await page.goto(`${BASE_URL}/sessions/${first2}`, { waitUntil: 'networkidle0' });
  await page.$$eval('.card-head .btn', (bs) => bs.find((b) => b.innerText.trim() === 'Cancel').click());
  await page.waitForSelector('.modal label.check input');
  await page.$eval('.modal label.check input', (x) => x.click());
  await page.$$eval('.modal input.input, .modal textarea', (xs) => xs.at(-1).focus());
  await page.keyboard.type('Stopped coming (test)');
  await page.keyboard.press('Tab');
  await page.waitForFunction(() => !document.querySelector('.modal .btn-danger').disabled);
  await page.click('.modal .btn-danger');
  await dialog(page);
  await waitDialogText(page, /Priya Nair is free on \w+ \d+ \w+, 1:10 AM–2:10 AM\./);
  const deeRow = await row(page, dee.first);
  console.log('weekly, student busy:', deeRow);
  assert.match(deeRow.text, /60 min · weekly/);
  assert.match(deeRow.text, /The student has another class at that time/);
  assert.match(deeRow.button, /^Move every \w+ \(2 classes\)/, 'the button says that every week moves');
  const later = () => page.evaluate(() => { const x = [...document.querySelectorAll('.modal')].find((m) => /This time is free now/.test(m.innerText)).querySelector('label.check input'); return x ? x.checked : null; });
  assert.equal(await later(), true, 'a whole weekly plan left: "also the later weeks" starts ticked');
  await page.screenshot({ path: `${SCREENSHOT_DIR}/free-slot-weekly-desktop.png` });
  await axe(page, 'Free time dialog, weekly', '.modal');
  // "Not now", then the same offer again from the cancelled class's own page.
  await page.evaluate(() => [...document.querySelectorAll('.modal')].find((m) => /This time is free now/.test(m.innerText)).querySelector('.form-actions .btn').click());
  await page.waitForFunction(() => ![...document.querySelectorAll('.modal')].some((m) => /This time is free now/.test(m.innerText)));
  await page.waitForSelector('.fs-fill button');
  await page.screenshot({ path: `${SCREENSHOT_DIR}/free-slot-cancelled-class.png` });
  await page.click('.fs-fill button');
  await dialog(page);
  assert.equal(await later(), false, 'opened for one cancelled class: only that day unless ticked');
  assert.match((await row(page, dee.first)).button, /^Move anyway/, 'this week only: the clash is on the row, one tap confirms it');
  await page.evaluate(() => [...document.querySelectorAll('.modal')].find((m) => /This time is free now/.test(m.innerText)).querySelector('label.check input').click());
  await page.waitForFunction((n) => /^Move every/.test([...document.querySelectorAll('.fs-list .sc-row')].find((x) => x.innerText.includes(n)).querySelector('button').innerText), {}, dee.first);
  // Every week: the clashes are listed first (nothing moves yet), then "Move anyway" confirms what was listed.
  await move(page, dee.first);
  await waitDialogText(page, new RegExp(`The student is busy then\\..*${dee.first} Free has Physics · ${dee.first} on \\w+ \\d+ \\w+ at 1:10 AM`));
  assert.deepEqual((await Promise.all(deeClasses.map(startOf))).map((x) => x.slice(11)).sort(), ['22:20', '22:20'], 'nothing moved before the clash was confirmed');
  assert.match((await row(page, dee.first)).button, /^Move anyway/);
  await page.screenshot({ path: `${SCREENSHOT_DIR}/free-slot-clash-desktop.png` });
  await move(page, dee.first);
  await waitDialogText(page, /Priya Nair is free on \w+ \d+ \w+, 2:20 AM–3:20 AM\./);
  const prev2 = iso(new Date(new Date(`${day2}T00:00:00Z`).getTime() - 864e5));
  assert.deepEqual((await Promise.all(deeClasses.map(startOf))).map((x) => x.slice(11)).sort(), ['21:10', '21:10'], 'both weekly classes now start at 1:10 UAE time');
  assert.ok((await Promise.all(deeClasses.map(startOf))).includes(`${prev2}T21:10`));
  // The time is taken again: the cancelled class says so instead of opening an empty dialog.
  await page.reload({ waitUntil: 'networkidle0' });
  await page.waitForSelector('.fs-fill button');
  await page.click('.fs-fill button');
  await page.waitForFunction(() => /No class can be moved here/.test(document.body.innerText) && !document.querySelector('.fs-fill'), { timeout: 20000 });

  // ---- 1c. The class page: Reschedule to another day offers the time the class left ----
  await page.goto(`${BASE_URL}/sessions/${benClass}`, { waitUntil: 'networkidle0' });
  await page.$$eval('.card-head .btn', (bs) => bs.find((b) => b.innerText.trim() === 'Reschedule').click());
  await page.waitForSelector('.modal input[type=date]');
  await page.$eval('.modal input[type=date]', (input, v) => { input.value = v; input.dispatchEvent(new Event('change', { bubbles: true })); }, iso(new Date(base.getTime() + 864e5 * 2)));
  await page.$$eval('.modal .form-actions .btn', (bs) => bs.at(-1).click());
  await dialog(page);
  await waitDialogText(page, /Priya Nair is free on \w+ \d+ \w+, 1:10 AM–2:10 AM\./);
  assert.match((await row(page, cyd.first)).button, /^Move to 1:10 AM/);
  await page.evaluate(() => [...document.querySelectorAll('.modal')].find((m) => /This time is free now/.test(m.innerText)).querySelector('.form-actions .btn').click());
  await post(`sessions/${benClass}/reschedule`, { timeZoneId: 'Asia/Dubai', localDate: day, localStartTime: '01:10:00', durationMinutes: 60, reason: 'Back (test)', rowVersion: (await get(`sessions/${benClass}`)).rowVersion });
  assert.deepEqual(consoleErrors, [], 'console errors (admin, weekly)');
  assert.deepEqual(failedRequests.filter((r) => !r.includes('/files/download')), [], 'failed requests (admin, weekly)');

  // ---- 1d. Cancelled because the teacher is away: her other classes are not offered the time ----
  const awayClass = (await post('sessions/batch', { items: [item(chemistry, ana, day, '00:05:00', 60)] })).sessionIds[0];
  await page.goto(`${BASE_URL}/students/${ana.id}`, { waitUntil: 'networkidle0' });
  await page.waitForFunction(() => document.querySelectorAll('#classes .sc-row').length === 1);
  await page.$eval('#classes .sc-cancel', (b) => b.click());
  await page.waitForSelector('#sc-note');
  await page.$$eval('.modal .pick', (bs) => bs.find((b) => /Teacher absent/.test(b.innerText)).click());
  await page.type('#sc-note', 'Teacher unwell (test)');
  await page.waitForFunction(() => !document.querySelector('.modal .btn-danger').disabled);
  await page.click('.modal .btn-danger');
  await page.waitForFunction(() => document.querySelectorAll('#classes .sc-row').length === 0);
  await wait(1500);
  assert.equal(await dialogText(page), '', 'no offer when the teacher is away');
  await page.goto(`${BASE_URL}/sessions/${awayClass}`, { waitUntil: 'networkidle0' });
  await page.waitForSelector('.card-head');
  assert.equal(await page.$('.fs-fill'), null, 'the cancelled class does not offer its time either');
  assert.deepEqual(consoleErrors, [], 'console errors (admin, teacher away)');

  // ---- 2. A student asks to reschedule; the teacher accepts and moves her next class into the freed time ----
  const newPassword = `Fs-${Math.random().toString(36).slice(2, 10)}9`;
  await post('me/password', { currentPassword: ben.temporaryPassword, newPassword }, headers(await loginWith(ben.email, ben.temporaryPassword)));
  const benH = headers(await loginWith(ben.email, newPassword));
  await post('class-requests', { sessionId: benClass, kind: 'Reschedule', proposedDate: nextDay, proposedTime: '01:10:00', reason: 'School event (test)' }, benH);

  const ctx = await browser.createBrowserContext();
  const t = await newPage(ctx, viewports.mobile);
  await signIn(t.page, users.privateTeacher);
  await t.page.goto(`${BASE_URL}/class-requests`, { waitUntil: 'networkidle0' });
  const card = async () => t.page.evaluateHandle((n) => [...document.querySelectorAll('.pr-title')].find((x) => x.innerText.includes(n)).closest('article, li, .card, section'), ben.first);
  await t.page.waitForFunction((n) => [...document.querySelectorAll('.pr-title')].some((x) => x.innerText.includes(n)), {}, ben.first);
  const c = await card();
  await t.page.waitForFunction((el) => { const b = [...el.querySelectorAll('button')].find((x) => /Accept and move/.test(x.innerText)); return b && !b.disabled; }, {}, c);
  await t.page.evaluate((el) => [...el.querySelectorAll('button')].find((x) => /Accept and move/.test(x.innerText)).click(), c);
  await dialog(t.page);
  // The teacher is in India: 1:10 AM UAE time is 2:40 AM for her, and the dialog does not name her to herself.
  await waitDialogText(t.page, /You are free on \w+ \d+ \w+, 2:40 AM–3:40 AM\./);
  assert.match((await row(t.page, cyd.first)).button, /^Move to 2:40 AM/);
  assert.equal(await t.page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, 'no sideways scroll (teacher, phone)');
  await t.page.screenshot({ path: `${SCREENSHOT_DIR}/free-slot-teacher-mobile.png` });
  await move(t.page, cyd.first);
  await t.page.waitForFunction((n) => !([...document.querySelectorAll('.fs-list .sc-row')].some((x) => x.innerText.includes(n) && /Move to 2:40 AM/.test(x.innerText))), { timeout: 20000 }, cyd.first);
  for (let i = 0; i < 40 && await startOf(cydClass) !== `${prevUtc}T21:10`; i++) await wait(250);
  assert.equal(await startOf(cydClass), `${prevUtc}T21:10`, 'the teacher moved her next class into the freed time');
  assert.equal((await get(`sessions/${cydClass}`)).timeZoneId, 'Asia/Dubai', 'moved by a teacher in India, the class keeps the zone it was booked in');
  assert.equal((await startOf(benClass)).slice(0, 10), day, 'the student\'s class went to the day asked for');
  assert.deepEqual(t.consoleErrors, [], 'console errors (teacher)');
  assert.deepEqual(t.failedRequests.filter((r) => !r.includes('/files/download')), [], 'failed requests (teacher)');
  await ctx.close();
  console.log('Free time flow passed.');
} catch (e) {
  for (const p of await browser.pages()) {
    if (!p.url().startsWith(BASE_URL)) continue;
    await p.screenshot({ path: `${SCREENSHOT_DIR}/free-slot-failure.png`, fullPage: true }).catch(() => {});
    console.error('at', p.url(), '\n', await p.evaluate(() => (document.querySelector('.modal') ?? document.body).innerText.replace(/\s+/g, ' ').slice(0, 600)).catch(() => ''));
  }
  throw e;
} finally {
  await browser.close();
  // Leave nothing behind: the classes of this run would clash with the next run's.
  const from = new Date().toISOString(), to = new Date(Date.now() + 864e5 * 70).toISOString();
  for (const p of people)
    for (const c of (await get(`sessions?studentId=${p.id}&fromUtc=${from}&toUtc=${to}`)).filter((x) => x.status === 'Scheduled'))
      await post(`sessions/${c.id}/cancel`, { reason: 'Browser check finished (test data)', kind: 'Other' });
}
