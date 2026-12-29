// "Add classes" as the centre uses it (owner request 2026-12-26), in a real browser on local fictional data:
//  1. a student without hours: "Add hours for … first" is shown as soon as the student is picked, Create stays off;
//  2. with hours: the free hours and the classes already booked are listed, and a booked class can be changed or cancelled there;
//  3. a subject with exactly one teacher fills the teacher in;
//  4. times are typed in the admin's own time (no time-zone line or switch); a student in Saudi Arabia and a teacher in
//     India are told their own time; "Different each day" gives every day its own start time;
//  5. Cancel and Create are the last thing on the page; the student's page lists the same classes with Change / Cancel.
import assert from 'node:assert/strict';
import fs from 'node:fs';
import { launch, newPage, signIn, users, viewports, demoPassword, BASE_URL, SCREENSHOT_DIR } from './browser.mjs';

const API = process.env.API_BASE_URL ?? 'http://localhost:5080/api/v1';
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
const text = (page, sel) => page.$eval(sel, (el) => el.innerText.replace(/\s+/g, ' '));
const waitText = (page, sel, re) => page.waitForFunction((s, src) => new RegExp(src).test((document.querySelector(s)?.innerText ?? '').replace(/\s+/g, ' ')), { timeout: 20000 }, sel, re.source);
const tile = (page, group, label) => page.$$eval(`${group} button`, (bs, t) => bs.find((x) => x.innerText.split('\n')[0].trim() === t).click(), label);
const setValue = (page, selector, value) => page.$eval(selector, (input, v) => { input.value = v; input.dispatchEvent(new Event('change', { bubbles: true })); }, value);
const clickText = (page, sel, re) => page.$$eval(sel, (els, src) => els.find((e) => new RegExp(src).test(e.innerText)).click(), re.source);
const iso = (d) => d.toISOString().slice(0, 10);
// "This time is free now" may follow a change or a cancel when the teacher has other classes that day (see free-slot.mjs): not part of this check.
const dismissFreeTime = async (page) => { await wait(700); await page.evaluate(() => [...document.querySelectorAll('.modal')].find((m) => /This time is free now/.test(m.innerText))?.querySelector('.form-actions .btn').click()); };
// Accessibility scan (axe-core, WCAG 2.1 A/AA) of what is on screen now: serious and critical findings fail the check.
const axeSource = fs.readFileSync(new URL('../node_modules/axe-core/axe.min.js', import.meta.url), 'utf8');
const axe = async (page, label, context = 'main') => {
  await page.evaluate(axeSource);
  const found = await page.evaluate(async (ctx) => (await window.axe.run(ctx, { runOnly: ['wcag2a', 'wcag2aa', 'wcag21aa'] })).violations
    .filter((v) => v.impact === 'serious' || v.impact === 'critical').map((v) => `${v.id}: ${v.help} (${v.nodes.map((n) => n.target.join(' ')).slice(0, 3).join(' | ')})`), context);
  assert.deepEqual(found, [], `accessibility: ${label}`);
  console.log(`axe ok: ${label}`);
};

const login = async (email) => (await (await fetch(`${API}/auth/login`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ email, password: demoPassword(), deviceName: 'e2e' }) })).json()).accessToken;
const h = { 'content-type': 'application/json', authorization: `Bearer ${await login(users.admin)}` };
// Times follow the device a person uses (2026-12-29). This check runs on one machine, so it says where each person is:
// the admin on this machine's zone (set to the UAE below), the teacher on a device in India.
await fetch(`${API}/me/time-zone`, { method: 'PUT', headers: { 'content-type': 'application/json', authorization: `Bearer ${await login(users.privateTeacher)}` }, body: JSON.stringify({ timeZoneId: 'Asia/Kolkata' }) });
const get = async (path) => (await fetch(`${API}/${path}`, { headers: h })).json();
const post = async (path, body) => { const r = await fetch(`${API}/${path}`, { method: 'POST', headers: h, body: JSON.stringify(body) }); assert.ok(r.ok, `${path}: HTTP ${r.status} ${await r.clone().text()}`); return r.json().catch(() => ({})); };

// Fictional student in Saudi Arabia, created by the admin, with no hours yet.
const tag = Math.random().toString(36).slice(2, 8);
const first = `Zayd${tag}`;
const student = await post('students', { fullName: `${first} Flow (Demo Student)`, email: `flow-${tag}@horizon.example.test`, studentCode: `FL-${tag}`, timeZoneId: 'Asia/Riyadh' });
const subjects = await get('academics/subjects');
const chemistry = subjects.find((s) => s.name === 'Chemistry' && s.teachers.length === 1 && /Priya/.test(s.teachers[0].name));
const physics = subjects.find((s) => s.name === 'Physics' && s.teachers.length === 1 && /Daniel/.test(s.teachers[0].name));
assert.ok(chemistry && physics, 'demo subjects with exactly one teacher');

// Dates far from the demo timetable but inside the 60 days the "already booked" list covers; early-morning times never clash.
const base = new Date(Date.now() + 864e5 * (30 + Math.floor(Math.random() * 15)));
const bookedDay = iso(base);
const planDay = iso(new Date(base.getTime() + 864e5 * 3));

const browser = await launch();
try {
  const { page, consoleErrors, failedRequests } = await newPage(browser, viewports.desktop);
  await page.emulateTimezone('Asia/Dubai');
  await signIn(page, users.admin);

  // ---- 1. No hours: said before anything is planned ----
  await page.goto(`${BASE_URL}/sessions/new?studentId=${student.id}`, { waitUntil: 'networkidle0' });
  await waitText(page, '.bk-ready', new RegExp(`Add hours for ${first} first`));
  assert.equal(await page.$eval('.bk-actions .planner-create', (b) => b.disabled), true, 'Create is off without hours');
  assert.ok(await page.$(`.bk-ready a[href="/students/${student.id}#fees"]`), 'Add hours link');
  await waitText(page, '.planner-summary', new RegExp(`Add hours for ${first}`));
  assert.doesNotMatch(await text(page, '.planner-layout'), /Times are in/, 'no "Times are in …" line');
  assert.equal(await page.$('[aria-label="Time zone of this time"]'), null, 'no time-zone switch');
  await page.screenshot({ path: `${SCREENSHOT_DIR}/add-classes-no-hours-desktop.png`, fullPage: true });
  await page.setViewport(viewports.mobile); await wait(400);
  assert.match(await text(page, '.bk-bar'), /Add hours first/);
  await page.screenshot({ path: `${SCREENSHOT_DIR}/add-classes-no-hours-mobile.png` });
  await page.setViewport(viewports.desktop);

  // ---- 2. Hours added and two classes booked: both are listed on the screen ----
  await post(`students/${student.id}/packages`, { hours: 10, price: 5000 });
  const mk = (subject, date, time) => ({ title: `${subject.name} · ${first}`, sessionType: 'OneToOne', teacherId: subject.teachers[0].id, subjectId: subject.id, studentIds: [student.id],
    timeZoneId: 'Asia/Dubai', localDate: date, localStartTime: time, durationMinutes: 60, deliveryMode: 'InPerson' });
  // One weekly plan: the same weekday two weeks running (so there is a weekly pattern and "later classes" to change).
  const booked = await post('sessions/batch', { items: [{ ...mk(physics, bookedDay, '03:10:00'),
    recurrence: { frequency: 'Weekly', interval: 1, days: ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'][base.getUTCDay()], endDate: iso(new Date(base.getTime() + 864e5 * 7)) } }] });
  assert.equal(booked.sessionIds.length, 2);
  await page.reload({ waitUntil: 'networkidle0' });
  await waitText(page, '.bk-ready', /8 h free to book · 10 h left, 2 h already booked/);
  await page.waitForFunction(() => document.querySelectorAll('.bk-booked .sc-row').length === 2);
  assert.match(await text(page, '.bk-booked'), /Already booked.*Physics.*3:10–4:10 AM/);
  assert.match(await text(page, '.bk-booked .sc-weekly'), /3:10 AM · Physics · Daniel · 2 classes/, 'the weekly pattern is summarised');

  // ---- 3. One teacher for the subject: filled in ----
  await page.waitForFunction(() => { const el = document.querySelector('#subject'); return el && !el.disabled && el.options.length > 1; });
  await page.select('#subject', 'other');
  await page.waitForFunction(() => document.querySelectorAll('#subject optgroup').length > 0);
  await page.select('#subject', chemistry.id);
  await page.waitForFunction(() => /Priya/.test(document.querySelector('#teacher')?.selectedOptions[0]?.textContent ?? ''));
  console.log('teacher filled in:', await page.$eval('#teacher', (s) => s.selectedOptions[0].textContent.trim()));

  // ---- 4. Own time, other people's time, a different time per day ----
  await tile(page, '[aria-labelledby="start-l"]', 'Pick a date');
  await page.waitForSelector('#date');
  await setValue(page, '#date', planDay);
  await setValue(page, '#start', '07:30');
  await tile(page, '[aria-labelledby="span-l"]', '1 week');
  await page.waitForFunction(() => document.querySelectorAll('.day-picks .day-pick[aria-pressed=true]').length === 1);
  // The day after the start day, so the plan is two days of one week.
  await page.$$eval('.day-picks .day-pick', (bs) => { const i = bs.findIndex((b) => b.getAttribute('aria-pressed') === 'true'); bs[(i + 1) % 7].click(); });
  await waitText(page, '.planner-summary', /2 classes ready/);
  await waitText(page, '#tz-help', new RegExp(`Your time\\. ${first} sees 6:30 AM Saudi time`));
  assert.match(await text(page, '.wk-list'), new RegExp(`Priya sees 9:00 AM India time · ${first} sees 6:30 AM Saudi time`));

  await clickText(page, '.bk-mode button', /Different each day/);
  await page.waitForFunction(() => document.querySelectorAll('.wk-row.picker .wk-time input[type=time]').length === 2);
  const second = await page.$$eval('.wk-row.picker .wk-time input', (xs) => xs[1].id);
  await setValue(page, `#${second}`, '08:45');
  await page.select(`#${second.replace('-time', '-len')}`, '90'); // that day is also longer than the other
  await waitText(page, '.planner-summary', /2 classes ready/);
  await waitText(page, '.planner-summary', /8:45 AM · 1½ hours/);
  await waitText(page, '.planner-summary', /Uses 2\.5 h of/);
  assert.match(await text(page, '.wk-list'), new RegExp(`Priya sees 10:15 AM India time · ${first} sees 7:45 AM Saudi time`));
  console.log('summary:', (await text(page, '.bk-lines')));

  // ---- 5. Cancel and Create are the last thing on the page ----
  const order = await page.evaluate(() => {
    const layout = document.querySelector('.planner-layout');
    const actions = layout.querySelector('.bk-actions');
    const visible = [...layout.children].filter((c) => getComputedStyle(c).display !== 'none');
    return { last: visible.at(-1) === actions, labels: [...actions.querySelectorAll('.btn')].map((b) => b.innerText.trim()),
      below: [...layout.children].filter((c) => c !== actions && getComputedStyle(c).display !== 'none').every((c) => c.getBoundingClientRect().bottom <= actions.getBoundingClientRect().top + 1) };
  });
  assert.deepEqual(order, { last: true, labels: ['Cancel', 'Create 2 classes'], below: true });

  for (const [label, vp] of [['desktop', viewports.desktop], ['tablet', viewports.tablet], ['mobile', viewports.mobile]]) {
    await page.setViewport(vp); await wait(500);
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, `no sideways scroll at ${label}`);
    await page.screenshot({ path: `${SCREENSHOT_DIR}/add-classes-plan-${label}.png`, fullPage: true });
  }
  await page.setViewport(viewports.desktop); await wait(300);
  await axe(page, 'Add classes, plan ready');

  // ---- 2b. Change the booked weekly classes (another subject, its teacher, a new time; this and the later ones) and cancel one ----
  await page.$$eval('.bk-booked .sc-row', (rows) => rows[0].querySelector('.sc-actions .btn').click());
  await page.waitForSelector('#sc-start');
  await setValue(page, '#sc-start', '03:40');
  // Everything about the class can be changed here. Another subject: the student's own first, the rest by class;
  // the subject's only teacher is filled in.
  assert.equal(await page.$eval('#sc-subject', (x) => x.value), physics.id, 'the class\'s subject is selected');
  assert.ok(await page.$eval('#sc-subject', (x) => x.querySelectorAll('optgroup').length) >= 1, 'subjects are grouped by class');
  assert.match(await page.$eval('#sc-teacher', (x) => x.selectedOptions[0].textContent), /Daniel/);
  await page.select('#sc-subject', chemistry.id);
  await page.waitForFunction(() => /Priya/.test(document.querySelector('#sc-teacher').selectedOptions[0].textContent));
  await waitText(page, '.sc-sees', new RegExp(`Priya sees 5:10 AM India time · ${first} sees 2:40 AM Saudi time`));
  // One class is the rule: the button says so until the later weeks are chosen, and then the dates are listed.
  await waitText(page, '.modal .form-actions .btn-primary', /^Change this class$/);
  await waitText(page, '.modal .cc-affected', /Only the class on .* changes\. Every other class stays as it is\./);
  await clickText(page, '.modal .choice-pills .pick', /This and later \w+days \(2\)/);
  await waitText(page, '.modal .form-actions .btn-primary', /^Change 2 classes$/);
  assert.equal(await page.$$eval('.modal .cc-dates li', (xs) => xs.length), 2, 'both dates are listed');
  await page.screenshot({ path: `${SCREENSHOT_DIR}/add-classes-change-dialog.png` });
  await axe(page, 'Change class dialog', '.modal');
  await clickText(page, '.modal .form-actions .btn', /Change 2 classes/);
  await page.waitForFunction(() => { const rows = [...document.querySelectorAll('.bk-booked .sc-row')].map((r) => r.innerText.replace(/\s+/g, ' ')); return rows.length === 2 && rows.every((r) => /3:40–4:40 AM Chemistry Priya/.test(r)); });
  assert.match(await text(page, '.bk-booked .sc-weekly'), /3:40 AM · Chemistry · Priya · 2 classes/);
  await dismissFreeTime(page);
  // ---- Cancel: only that class, the dates of a wider choice are listed, and Undo puts it back ----
  const rowCount = (n) => page.waitForFunction((want) => document.querySelectorAll('.bk-booked .sc-list:not([aria-label]) .sc-row').length === want, {}, n);
  await page.$$eval('.bk-booked .sc-row', (rows) => rows[0].querySelector('.sc-cancel').click());
  await page.waitForSelector('#sc-note');
  assert.equal(await page.$eval('.modal .btn-danger', (b) => b.disabled), true, 'a note is needed to cancel');
  await waitText(page, '.modal .btn-danger', /^Cancel this class$/);
  await waitText(page, '.modal .cc-affected', /Only this class is cancelled: .*\. The 1 later class of this weekly plan stays as it is\./);
  await clickText(page, '.modal .choice-pills .pick', /This and all later classes \(2\)/);
  await waitText(page, '.modal .btn-danger', /^Cancel 2 classes$/);
  assert.equal(await page.$$eval('.modal .cc-dates li', (xs) => xs.length), 2, 'both dates are listed before a plan is cancelled');
  await page.screenshot({ path: `${SCREENSHOT_DIR}/add-classes-cancel-plan.png` });
  await clickText(page, '.modal .choice-pills .pick', /Only this class/);
  await waitText(page, '.modal .btn-danger', /^Cancel this class$/);
  await page.screenshot({ path: `${SCREENSHOT_DIR}/add-classes-cancel-dialog.png` });
  await axe(page, 'Cancel class dialog', '.modal');
  await page.type('#sc-note', 'By mistake (test)');
  await page.waitForFunction(() => !document.querySelector('.modal .btn-danger').disabled);
  await page.click('.modal .btn-danger');
  await rowCount(1); // the later class of the plan is untouched
  await dismissFreeTime(page);
  await waitText(page, '.bk-booked .sc-undo', /Chemistry on .* was cancelled\./);
  await page.screenshot({ path: `${SCREENSHOT_DIR}/add-classes-undo.png` });
  await page.click('.bk-booked .sc-undo .btn');
  await rowCount(2);
  await page.waitForFunction(() => !document.querySelector('.bk-booked .sc-undo') && !document.querySelector('.bk-booked .sc-gone'));

  // Cancelled for good: it is kept under "Cancelled classes" with its note, and can be put back from there.
  await page.$$eval('.bk-booked .sc-row', (rows) => rows[1].querySelector('.sc-cancel').click());
  await page.waitForSelector('#sc-note');
  assert.equal(await page.$('.modal .choice-pills'), null, 'the last class of a plan has nothing later to choose');
  await page.type('#sc-note', 'Family trip (test)');
  await page.waitForFunction(() => !document.querySelector('.modal .btn-danger').disabled);
  await page.click('.modal .btn-danger');
  await rowCount(1);
  await dismissFreeTime(page);
  await clickText(page, '.bk-booked .sc-gone .easy-link', /Cancelled classes \(1\)/);
  await waitText(page, '.bk-booked .sc-row-gone', /Cancelled: Family trip \(test\).*Put back/);
  await axe(page, 'Cancelled classes list', '.bk-booked');
  await page.screenshot({ path: `${SCREENSHOT_DIR}/add-classes-cancelled-list.png` });
  await clickText(page, '.bk-booked .sc-gone .easy-link', /Hide cancelled classes/);
  await waitText(page, '.bk-ready', /9 h free to book · 10 h left, 1 h already booked/);
  await waitText(page, '.planner-summary', /2 classes ready/);
  await page.setViewport(viewports.mobile); await wait(400);
  await page.$$eval('.bk-booked .sc-row', (rows) => rows[0].querySelector('.sc-actions .btn').click());
  await page.waitForSelector('#sc-start');
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, 'no sideways scroll with the dialog on a phone');
  await page.screenshot({ path: `${SCREENSHOT_DIR}/add-classes-change-dialog-mobile.png` });
  await clickText(page, '.modal .form-actions .btn', /Close/);
  await page.setViewport(viewports.desktop); await wait(300);

  // ---- Create, then check what was stored and what each person sees ----
  await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle0' }), page.click('.bk-actions .planner-create')]);
  const from = new Date(Date.now()).toISOString(), to = new Date(Date.now() + 864e5 * 70).toISOString();
  const all = (await get(`sessions?studentId=${student.id}&fromUtc=${from}&toUtc=${to}`)).filter((s) => s.status === 'Scheduled').sort((a, b) => a.startUtc.localeCompare(b.startUtc));
  const chem = all.filter((s) => s.subjectName === 'Chemistry');
  assert.deepEqual(chem.map((s) => `${s.startUtc.slice(11, 16)} ${(new Date(s.endUtc) - new Date(s.startUtc)) / 6e4}`).sort(), ['03:30 60', '04:45 90', '23:40 60'], '07:30 (1 h) and 08:45 (1½ h) UAE time are stored in UTC; the changed class is Chemistry now');
  assert.deepEqual(all.filter((s) => s.subjectName === 'Physics'), [], 'no Physics class is left');
  assert.deepEqual(chem.filter((s) => s.startUtc.slice(11, 16) === '23:40').map((s) => `${s.title} | ${s.teacherName.split(' ')[0]}`), [`Chemistry · ${first} | Priya`], 'the changed class: 03:40 UAE time, Chemistry in its title, given to Priya');

  // The student's page: the same list, with Change / Cancel.
  await page.goto(`${BASE_URL}/students/${student.id}`, { waitUntil: 'networkidle0' });
  await page.waitForFunction(() => document.querySelectorAll('#classes .sc-row').length === 3);
  assert.equal(await page.$$eval('#classes .sc-actions', (xs) => xs.length), 3);
  await page.$eval('#classes', (el) => el.scrollIntoView());
  await page.screenshot({ path: `${SCREENSHOT_DIR}/add-classes-student-page-desktop.png` });
  await page.setViewport(viewports.mobile); await wait(400);
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, 'no sideways scroll on the student page');
  await page.$eval('#classes', (el) => el.scrollIntoView());
  await page.screenshot({ path: `${SCREENSHOT_DIR}/add-classes-student-page-mobile.png` });

  // On a phone the cancel dialog fits, and "which classes" is a dropdown list that starts at "Only this class".
  await page.$$eval('#classes .sc-row', (rows) => rows.find((r) => /8:45/.test(r.innerText) || true).querySelector('.sc-cancel').click());
  await page.waitForSelector('#sc-note');
  await waitText(page, '.modal .btn-danger', /^Cancel this class$/);
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, 'no sideways scroll with the cancel dialog on a phone');
  await page.screenshot({ path: `${SCREENSHOT_DIR}/add-classes-cancel-dialog-mobile.png` });
  await axe(page, 'Cancel class dialog (phone)', '.modal');
  await clickText(page, '.modal .form-actions .btn', /Keep class/);
  await page.setViewport(viewports.desktop); await wait(300);

  // The cancelled class's own page offers "Put class back" and asks before doing it.
  const gone = await get(`sessions/cancelled?studentId=${student.id}`);
  assert.equal(gone.length, 1);
  assert.equal(gone[0].canRestore, true);
  await page.goto(`${BASE_URL}/sessions/${gone[0].id}`, { waitUntil: 'networkidle0' });
  await clickText(page, '.card-head .btn', /Put class back/);
  await waitText(page, '.modal', /goes back on the calendar at the same time, with the same teacher/);
  await page.screenshot({ path: `${SCREENSHOT_DIR}/class-page-put-back.png` });
  await axe(page, 'Put class back dialog', '.modal');
  await clickText(page, '.modal .form-actions .btn', /Close/);

  assert.deepEqual(consoleErrors, [], 'console errors');
  assert.deepEqual(failedRequests.filter((r) => !r.includes('/files/download')), [], 'failed requests');

  // The teacher in India sees her own time; she can change her own class but is not offered another teacher's.
  const ctx = await browser.createBrowserContext();
  const t = await newPage(ctx, viewports.desktop);
  await t.page.emulateTimezone('Asia/Kolkata');
  await signIn(t.page, users.privateTeacher);
  await t.page.goto(`${BASE_URL}/students/${student.id}`, { waitUntil: 'networkidle0' });
  await t.page.waitForFunction(() => document.querySelectorAll('#classes .sc-row').length === 3);
  const teacherRows = await t.page.$$eval('#classes .sc-row', (rows) => rows.map((r) => r.innerText.replace(/\s+/g, ' ')));
  console.log('teacher (India) sees:', teacherRows);
  assert.ok(teacherRows.some((r) => /9:00–10:00 AM Chemistry/.test(r)) && teacherRows.some((r) => /10:15–11:45 AM Chemistry/.test(r)) && teacherRows.some((r) => /5:10–6:10 AM Chemistry/.test(r)), 'India time for the teacher');
  // A teacher can move her own class but is not offered the teacher list (giving a class away is the admin's decision).
  await t.page.$$eval('#classes .sc-row', (rows) => rows[0].querySelector('.sc-actions .btn').click());
  await t.page.waitForSelector('#sc-start');
  assert.equal(await t.page.$('#sc-teacher'), null, 'no teacher choice for a teacher');
  await ctx.close();
  console.log('Add classes flow passed.');
} catch (e) {
  // What the screen said when a step failed.
  for (const p of await browser.pages()) {
    if (!p.url().startsWith(BASE_URL)) continue;
    await p.screenshot({ path: `${SCREENSHOT_DIR}/add-classes-failure.png`, fullPage: true }).catch(() => {});
    console.error('at', p.url(), '\n', await p.evaluate(() => (document.querySelector('.planner-summary') ?? document.body).innerText.replace(/\s+/g, ' ').slice(0, 600)).catch(() => ''));
  }
  throw e;
} finally {
  await browser.close();
  // Leave nothing behind: the classes of this run would clash with the next run's.
  const from = new Date().toISOString(), to = new Date(Date.now() + 864e5 * 70).toISOString();
  for (const c of (await get(`sessions?studentId=${student.id}&fromUtc=${from}&toUtc=${to}`)).filter((x) => x.status === 'Scheduled'))
    await post(`sessions/${c.id}/cancel`, { reason: 'Browser check finished (test data)', kind: 'Other' });
}
