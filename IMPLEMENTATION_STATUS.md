# Implementation status

Last updated: 2026-11-04. "Verified" means exercised by an automated test that was run and passed, or checked in a real browser. Anything not listed as verified has only been built/compiled.

## Landing page issues from the audit (2026-12-30, owner request)

- **Empty pages are not offered.** "Classes" and "Teachers" leave the menus, the side list, the sitemap and `llms.txt`
  while there is nothing on them (`PublicSitePages.For`); the addresses still open.
- **No "1 teacher".** A headline count is shown from two upwards (`WebsiteService` `Stat`).
- **One label per form.** Callback: "Request a callback". Demo: "Book a free demo" (button, dialog heading and
  submit). The enquiry page reached from a demo button (`/enquire/{code}?demo=1`) says it books a free demo and tags
  the lead "Free demo"; the plain enquiry link is unchanged. No new field was added to any form.
- **Who, when and how much under the first button.** Syllabi, the published classes (up to four by name, more as a
  count with the first and last; nothing until classes are published), the opening hours and the new **Fees** line (Admin ▸ Website, 200
  characters, shown as written; also beside the contact details).
- **What is still empty.** Admin ▸ Website lists what families look for and the saved site lacks (phone or WhatsApp,
  address, fees, hours, privacy statement, teachers, results or quotes) and where to add each.
- **One address for the website.** On the app and admin hosts `/tuition/{LANDING_CODE}` and below redirect
  permanently to the landing host, and so do their `sitemap.xml` and `llms.txt` (`deploy/oracle/Caddyfile`).
- **Lighter first load.** The hero picture comes in two sizes (`srcset`); the hero and two tour pictures were
  re-encoded (about 850 KB → 300 KB together; a phone at 2× now fetches a 63 KB hero).
- **Blog covers.** A post without its own picture and without a subject in its title gets one of the nine stock
  covers by its address (`ClassCovers.ForPost`), not the same one every time.

- **Phones: the main action stays within reach.** Once the first buttons scroll away, a bottom bar offers "Book a
  free demo" (and WhatsApp when a number is set); it steps aside at the callback form and the footer. Shown by
  `public-site.js`; without scripts the page is as before.
- **Checklist rows open their tab; sample privacy text.** "Start from a sample text" fills the privacy statement with
  wording that says only what the forms collect; nothing is published until the admin reads and saves it.
- **No "install the app" strip on the public enquiry form.**
- **Deploys load a changed Caddyfile safely.** `deploy.sh` validates it in a throwaway container, installs it only if
  valid, asks Caddy to load the file on every deploy and puts the previous file back if Caddy refuses (it used to
  copy the file and never load it). A new VM gets the file before the first start.
- Covered by `WebsiteTests` (fee line), `SitePostTests` (count rule) and `tests/e2e/puppeteer/landing.mjs` (phone and
  desktop; menus, sitemap, labels, the bar, the demo form, the admin list). The redirect has no automated check.
- After an independent review: the home page no longer claims classes from the catalogue or the ones "between" two
  published classes; the fee line shows even when it is the only fact; the sample privacy text no longer says
  teachers see fees or enquiries and leaves retention for the admin to write; the bar sticks instead of being fixed
  (a fixed element inside this container is misplaced in older Safari and Chrome).
  Left: the admin page still shows the app address of the website (it redirects); the bar was run in current Chrome
  only.

Not done here: the content itself (contact details, fees, privacy text, results, teachers chosen) is the admin's to
enter; publishing dates of posts are the admin's; the redirect and the new Caddy step of `deploy.sh` were not run locally (no Caddy or Docker here); the nine
stock covers were left as they are (900×600, 33–127 KB).

## Weak parts from the audit (2026-12-30, owner request)

- **Shorter pages on phones:** Academic structure folds chapters (and, under "Other courses", each course's subjects) until opened; Classes and Play & learn questions list 15 at a time with "Show more"; a student's page has a jump row (About, Subjects, Fees & hours, Chapters, Classes).
- **Old group teaching:** Batches and Private tuition no longer offer "New"; existing records stay and can be corrected.
- **AI assistant:** `GET ai/assistant` says whether it can answer (switched on and a provider set up). The student menu shows it only then; the page, opened directly, is "Search my class notes" and says so.
- **Install strip:** shown on the person's home screen only, not on every page.
- **Admin on `/teacher/profile`:** goes to the Teachers list instead of "Not found".
- **Accessibility:** label on Institution code; darker text on tinted surfaces (Finance, info panels, class-row buttons on phones, income and score figures); game boards are a labelled group of labelled buttons; class-prep table is keyboard-scrollable; completed-class links are 44 px on phones.
- **Left as they are:** game cells on a phone (a 9×9 board cannot give 44 px cells on a 375 px screen; they pass the 24 px minimum), and the owner decisions (6-character passwords, what a parent may do).

Checked with a crawl of every screen as admin, teacher and student at phone size and admin and student at desktop size: no overflow, no console errors, no accessibility findings.

## Hardening: the eight serious audit findings (2026-12-30, owner request)

| Finding | What changed | Where |
|---|---|---|
| A teacher could mark a future class completed (pay) | Completed only after the start, Live only from 15 min before until the end; refused for admins too; status changes audited; buttons hidden until then | `SchedulingService.SetStatusAsync`, `OverviewTab.razor` |
| A teacher could reach any student | Picker and booking limited to the teacher's own students (the admin books the first class); a cancelled class grants nothing; access ends 90 days after the last class | `AccessPolicy`, `PeopleService.StudentLookupAsync`, `SchedulingService` |
| Sign-in could be blocked for everyone | Limit per visitor (web app forwards the visitor's address, API trusts it from private addresses only); session renewal has its own allowance (`RateLimits:SessionPerMinute`, default 1200); a 429/5xx on renewal no longer signs the person out | `Api/Program.cs`, `CoreEndpoints.cs`, `Web/Program.cs`, `ApiClient.cs` |
| Uploads could fill the disk | Upload refused (`storage_full`) when it would leave under 3 GB free; nightly backup keeps the 3 newest file archives (14 days of database copies) and skips the archive, loudly, when it would not fit | `FileService.HasRoomFor`, `IFileStorage.FreeBytes`, `deploy/oracle/backup.sh` |
| A double tap could record a payment twice | The package row is version-checked when a payment is added or changed (second writer gets 409); the idempotency key is claimed before the command runs | `RowVersions.Touch`, `FeeService`, `IdempotencyFilter` |
| Attendance edits left no trace | `attendance.recorded` / `attendance.corrected` audit entries per student, before → after, never the note's words | `AttendanceService.MarkAsync` |
| The asker could not open a file on a doubt reply | The student who asked reads every file on their doubt | `FileService` |
| Reports showed "-48 h to resolve" | Demo doubt is now asked before it is resolved; the average never goes below zero | `DemoDataSeeder`, `ReportService` |

Tests: `HardeningTests` (7), `UploadRoomTests` (6), `tests/e2e/puppeteer/hardening.mjs`. Older tests that had a teacher
book a brand-new student now have the admin book that first class. Not changed: the online-payment confirmation path
(it records money that arrived and already checks the gateway's payment id).

## The class day: Join, times where you are, doubts by whose turn (2026-12-29, owner request)

Built:
* **Join for students.** A teacher has one class link of their own (`Teacher.MeetingUrl`; Profile ▸ *Your class link*,
  or the admin on the teacher form). A class with no link of its own is joined there (`SessionDetailDto.JoinUrl`), so a
  class booked without a link still has a Join button. A teacher without a link is told on their home.
* **Student home.** The next class is always the first card (`NextClassCard`): countdown, time, teacher, then the Join
  button from 15 minutes before until the end, or a plain line saying when Join opens or that the teacher has not added a
  link. It updates by itself (no reload). Then "Needs you", classes by day, due work. Progress numbers moved off the home.
  A "Your class is starting" notification goes out about 10 minutes before (also to the device).
* **Times where the person is.** The account's time zone follows the device in use (`ss-zone` → `PUT me/time-zone`);
  the zone picker on Profile is gone. Times inside notifications are written in the reader's zone (`NotificationTimes`).
  The booking screens are unchanged: the admin types their own time.
* **Doubts.** Every doubt is someone's turn (`DoubtTurns`): three counts and three sections on Doubt Centre for student
  and teacher, a count on the menu item, and notifications when a doubt is asked with no teacher yet (goes to the
  student's teachers, else the admins), followed up, solved or asked again.
Migration `TeacherClassLink` (one nullable column; no data change).

Second pass the same day (review of the above):
* The next class card moves on by itself when a class ends (`TeachingRules.NextClass`), words an in-person class as
  such instead of "no class link", and offers "Message your teacher" when the link is missing.
* The "Your class is starting" notice says what the person will find: "Open it to join", "It is in person", or that the
  link is missing (the teacher's copy opens Profile ▸ Your class link).
* Pages left open update themselves the moment a notification arrives (`LiveRefresh`: student home, teacher home, Doubt
  Centre), with a 60-second fallback and no loading flash.
* The admin sees who has no class link: a line on the admin home and a "No class link" badge on Teachers.
* A zone change also renews the access token, so the API's "today" follows at once; a visit that was offline retries.
* `add-classes-flow.mjs` now states where each person is (it relied on a teacher keeping an India zone on a UAE machine).

Third pass (an independent review of the diff, then fixes):
* Time zone: each signed-in device shows its own zone (kept in its web session, surviving token refreshes), so two
  devices on one account no longer fight; the account zone (last device used) only words notifications, and those now
  say the zone ("4:30 PM India time"). Assignment and exam notices, which carried bare UTC stamps, are worded the same
  way. A browser that hides its zone (reports UTC) is ignored. Session changes go through the token-refresh lock.
* Class link: handed out only while a class can still be joined (`CanStillBeJoined`), in the class and the calendar
  file; one "no class link" wording whatever the class was booked as (classes are booked "in person" by default); the
  Join button asks again after a failed fetch or a changed link; teachers are told to turn on the waiting room.
* Doubts: a follow-up on a doubt whose teacher has left goes to the administrators; the menu count is the page's own
  first number (teachers: includes doubts with no teacher yet; administrators: no count); the student home's number is exact.
* Load: pages refresh on a notification (settled over 2 s) and every 5 minutes, every minute only in the hour before
  and during a class.
Fourth pass (the review findings left open above, now closed):
* The teacher home and Tasks use the one "whose turn" rule: the home's "Doubts to answer" is a true count and includes
  doubts of the teacher's students that have no teacher yet, so it agrees with Doubt Centre and the menu.
* When a teacher takes a doubt that had no teacher, the other teachers' notifications about it are taken back (they
  could no longer open it).
* Reminders of a person's own class ignore quiet hours (`IgnoresQuietHours`).
* The teacher home's "today" is the day of the device asking (`dashboard/teacher?timeZoneId=`).

Uploads from a phone (owner report 2026-12-29): the form said "Choose a video file" with a file chosen, and attaching
notes or files did nothing. Cause: the phone's file picker puts the browser in the background, the live connection
drops, and the choice never reached the server. Every file input is now `FilePicker`, which sends the choice again once
the connection is back (`upload-after-reconnect.mjs`, 7 checks). 

Direct upload with a progress bar (owner request 2026-12-29): videos (Videos ▸ Add video, a class's Videos) and class
recordings are sent by the browser itself to the web app (`POST /upload/sessions/{id}/videos|recordings`, signed-in
session, the app's own header required), which passes the bytes on to the API as they arrive (no time limit, nothing
kept on the web server). The API still decides who may add to the class and checks the file. `UploadBar` shows the
name, the bar, "42% · 12 MB of 40 MB" and *Cancel upload*; the upload no longer needs the live connection (it was
also cut off after 100 seconds before), the form cannot be closed by accident meanwhile, and the screen is kept awake
where the device allows it. Not built: resuming a half-sent file after the browser is closed or the phone suspends
it. Checked by `video-upload.mjs` (28 checks).
Class materials (owner request 2026-12-29) upload the same way (`POST /upload/materials`), up to 50 MB; a larger file
is refused before it is sent. The API let only about 28 MB through for a material although 50 MB is the rule: its
request limit for `materials/file` is now 60 MB. Class notes are text and have no file.
Attachments (owner request 2026-12-29) go the same way, as soon as they are chosen: doubts (asking and replying), a
teacher's files on an assignment and a student's handed-in work (`POST /upload/files`,
`POST /upload/assignments/{id}/attachments`). Several files go one after the other; the page's Send/Save buttons wait;
the size rule of each kind (15 MB doubts, 25 MB work) is said before sending. Checked by `attachment-upload.mjs`
(15 checks). `FilePicker` remains for pictures and reports (question pictures, photos, school reports, website and
brand pictures, transcripts).

Progress a family can see (owner request 2026-12-29, from a comparison with other tuition services; parents still do
not sign in). A sent monthly progress report is now a page (`/progress/reports/{id}`): the student it is about (once
sent), the report's teacher and admins open it; anyone else gets "not found"; a deleted student's reports are not
shown. Students list their sent reports under My progress ▸ Monthly reports (`GET progress-reports/mine`), the
notification opens the report, and *Print or save as PDF* gives the family a copy. The page itself needs no database
change (the class report below adds one table). Checked by
`ProgressReportPageTests` and `progress-report.mjs` (15 checks). Public website: the study planner keeps the last plan
on the device (`localStorage`, never sent; *Clear plan* removes it), and the parent guide and the "How can parents
follow progress?" answer now say what the student account shows instead of "ask the centre".
The page also shows the month before (when that report was sent) and **What we covered**: what the month's shared
class reports say, by date and subject, with homework. A class the student was marked absent from is left out; a
teacher reading the page sees their own classes only; the month before shows figures only (never its remark).
Completed classes (owner request 2026-12-30): a student finds every class of theirs that is over in one list
(`/completed-classes`; menu, Home ▸ Go to, Timetable), latest first and grouped by month, with what was covered and the
homework from the shared class report and a link to each thing the class holds (report, notes, files and links, videos,
recordings, assignments); search by class, subject, what was covered or a note's title, and narrow by subject. "Over"
means completed, or its time has passed and it was not cancelled. `GET my/completed-classes` (students only;
`CompletedClassesService`) lists the student's own classes and counts only what the class page itself shows them
(shared report, published notes for participants, available recordings, assignments given to them). No schema change.
Checked by `CompletedClassesTests` (1 test) and `completed-classes.mjs` (26 checks). Not built: the same list on the
student's page for admins and teachers.
Class report (CLAUDE.md addendum F, built 2026-12-29): after a class its teacher (or an admin) answers four short
questions on the class page ▸ Class report: what was covered, how it went (only for a class with one student),
homework, what comes next. One per class (`SessionClassReport`, table `ClassReports`, unique per class; migration
`ClassReports` adds that table only). A draft is seen by the teacher and admins; *Share* tells the student once and
shows it first on their class page; sharing can be stopped; it is never deleted. It opens when the class starts and
never for a cancelled class (`GET/PUT sessions/{id}/report`). A save from a page that has not seen the latest
report is refused (409), also when that page thought there was none; "how it went" is hidden if the class later has
more than one student. The teacher's home lists held classes of the last three
days without a shared report as a gentle reminder. Files and links stay under Materials. Checked by `ClassReportTests`
(6 tests) and `class-report.mjs` (20 checks). Two independent reviews were run on this work and their findings fixed:
the form never loses what was typed (the required answer is checked in the form; only a real conflict offers to load
the newer report); the homework leads the student's notification and shows on their home as "Homework from your last
class" (latest shared report of the last 7 days); a cancelled class no longer shows its report to the student; "how it
went" is tied to the student it was written about (`UnderstandingStudentId`); saving attendance links to the report;
the teacher's reminder names the class and says when a draft only needs sharing; a draft monthly report can be
previewed before sending; the family SMS says where the full report is; print rules for reports of several pages.
Known limits: "What we covered" is live (sharing a class report later changes a monthly report already printed) and
shows at most 62 classes; a report of several pages was checked by style rules, not on paper. Not built from addendum F: syllabus/chapter mapping on the report, a
per-subject class history page.
Public website accessibility: on the information pages the current side link and the call-to-action label are ink on
the brand tint (the accent on its own tint was 4.36:1 with the BellMates colours), and links inside text are
underlined. Portal tour on the landing page (2026-12-29): `website.mjs` now passes with no problems. Its "misaligned"
and "selection lost" reports were the check measuring while a newly chosen screen was still animating in, and a moment
before the dialog's close event; the check now waits for animations to finish, and the page behind the enlarge dialog
follows the screenshot being looked at as it changes. Real faults fixed: the zoomed screenshot area can be reached and
scrolled with a keyboard, and in the editor's preview the brand and back-to-top links (not links there) no longer
carry a name.
Looked at and not built (each needs the owner's decision or conflicts with one): a parent sign-in or dashboard, a
mobile app, an in-app classroom or whiteboard (decision 2026-12-29: Meet/Zoom links), WhatsApp messages, teacher
ratings, a change-teacher request, a named mentor, parent meetings, a preferred time on the enquiry form (the form
must stay narrow).

Student home "Go to" and Messages tab (owner request 2026-12-29):
* "Go to" is a grid of six equal tiles (`ShortcutTiles`: Timetable, Assignments, Exams, Videos, Learning plan,
  Play & learn), three across at every width.
* Students have a fifth bottom tab, Messages, with the unread count (students only; Learning stays). Teachers and
  admins keep four tabs. Checked by `student-shell.mjs` (50 checks).
* The admin's "no class link" notice opens exactly those teachers (`/admin/teachers?show=no-link`, `teachers?noClassLink=true`).
* Tests: the two weak assertions are now exact, and the new tests use people they create themselves.
Verified: unit 430/430; integration 210/210 three times in a row (one earlier run had one failure in
`HoursAndPayTests`, a report total read while other tests were booking classes); `class-day.mjs` 45/45; `class-requests`,
`teacher-profile`, `admin-dashboard`, `shell-mobile` pass. Still open: older tests that share demo accounts or book
random dates can collide when run in parallel.

Verified after the third pass: unit 428/428 (`ClassDayRulesTests`: zone label, bare UTC stamps, clock-change hours,
`CanStillBeJoined`, `NextClass`); integration 208/208 (`ClassDayTests`, 8: also a finished class and the calendar file
give no link, the starting notice for classes booked "in person", a doubt whose teacher left); browser `class-day.mjs`
43/43 twice at 375/768/1440 with axe and no console errors or failed requests (also: two devices in two zones on one
account each keep their own time; a follow-up reaches the teacher's open page); `smoke`, `shell-mobile`,
`class-requests`, `mobile-audit` (64 screens; one earlier run lost its browser mid-screenshot), `teacher-profile`,
`admin-dashboard`, `add-classes-flow`, `push-notifications`, `session-persistence` pass. Not tested: the lock around
session changes under a real concurrent token refresh.
## Notifications on devices: Web Push (2026-12-29, owner request)

Built: every in-app notification is also sent to the person's devices with the open Web Push standard — Android
(browser or installed app), iPhone/iPad (installed to the Home Screen, iOS 16.4+) and desktop Chrome, Edge, Firefox and
Safari — and shown by the device itself, also while the app is closed; a tap opens the page it is about; the installed
app's icon carries the unread count. No third-party account: the server signs with its own key pair (`Push:Vapid`,
`push-keys` command) and encrypts each message for one device (`Infrastructure/Services/WebPush.cs`, RFC 8291/8292, no
new package). A strip in the shell offers "Turn on notifications" (after the install offer, 14-day "Not now"); Profile
has *This device* (on/off, blocked, iPhone not yet installed, not supported) with *Send a test*. A device belongs to
whoever signed in on it last, is removed at sign-out, and is forgotten when its push service says it has gone. The
existing switches apply (Profile ▸ "Notifications on my devices", quiet hours, muted kinds). The server only ever posts
to the browsers' push services. Migration `AddWebPushDevices` (two nullable columns, a longer token; no data change).

Verified: unit `WebPushTests` (18: the RFC 8291 worked example byte for byte, token signature, message size in any
script, address allow-list, bad keys); integration `PushTests` (7: delivery once with link, registration rules, device
ownership, sign-out, gone devices, the off switch, test message); full suites 400 unit / 200 integration passed.
Puppeteer `push-notifications.mjs`, a real round trip through Chrome's push service (messages accepted by FCM, decrypted
and shown by Chrome): 26/26 in three consecutive runs at 375/768/1440 after the last change, no console errors or
failed requests (24/24 in six runs before the two recovery checks were added).

Re-verified after Docker Desktop died on a full disk (2026-12-29): the integration suite and the browser check were
run against a throwaway PostgreSQL 16 on this Mac (`STUDENTSYNC_TEST_SQL`), not the PostgreSQL 18 container. `PushTests`
7/7; full suite 200/200 in 12 of 14 runs — the two failing runs were both
`IntegrationSettingsTests.Sms_and_payment_checks_call_the_provider_and_report_its_answer` (two tests share the fake SMS
provider and one read the other's request; not part of this work, still to fix).

Found in that re-run and fixed: the first message to a just-made subscription is sometimes refused or dropped by
Chrome's push service. When it answered "unknown device" the server forgot the device while the page still said "On".
Now *Send a test* that reaches no device subscribes the device afresh and says so ("…set up again: send another
test"), and the sender logs the push service's host and answer for refused, unreachable and timed-out sends (never the
address). The browser check presses *Send a test* again when a message does not arrive, as a person would, and
reports how many presses it took (once in ten runs it took two).

Not verified: a real iPhone or Android phone, Firefox and Safari (same standard, different push services); PostgreSQL
18 for the two late changes. Limits: an expired session keeps its
device subscribed until someone signs in or out there; opening a notification does not mark it read; a device the
server forgot during an ordinary notification (not a test) is re-saved only when the browser's own subscription
changes or the person presses *Send a test*; the parked Flutter app has no sender.

Deployed 2026-12-29 (owner: "deploy to the live"): database backed up first; key pair made once and stored in the
server's `api.env` (copy in the private deploy folder; `Push__Vapid__Subject=https://app.bellmates.org`); migration
`AddWebPushDevices` applied at API start; API and web redeployed. Checked: health and sign-in pages 200, the live
`service-worker.js` and `app.js` are the new ones, the running API has the three settings and logs no errors, and the
API VM reaches the Google, Apple and Mozilla push services. Not checked live: an actual notification arriving, because
that needs a signed-in person to press *Turn on* (real accounts are not used for testing).

## Add classes: booked classes, hours first, own time (2026-12-26, owner request)

Built: on `/sessions/new` the picked student's hours ("Add hours for … first" blocks; `GET /sessions/student-hours/{id}`),
unpaid fees (admin, warning only) and already-booked classes with their weekly pattern; Change (date, start, length, and
for admins the teacher; optionally the later classes of that weekday in the weekly plan) and Cancel from that list and
from the student's page (`Shared/StudentClasses.razor`); times typed in the signed-in person's own zone with "X sees …"
lines (the time-zone switch and "Times are in …" were removed); per-day subject, teacher, start time and length;
Cancel/Create as the last row. `ScheduleChangeType.TeacherChanged` added (enum stored as text: no migration).

Independent review the same day found and fixed: a teacher could cancel another teacher's classes through "cancel all
later classes" once a plan had two teachers; the series change used one teacher for clashes, history and notifications
(now per class); moved classes could land on each other; repeat changes were not notified (dedupe keys); the teacher was
not told about an office cancellation; a pending student request did not follow the class to its new teacher.

Verified locally (PostgreSQL 18 in Docker): unit 341/341; integration 175 tests, `ChangeClassTests` 5/5 and `HoursRuleTests`
pass; full runs end 174–175/175, the one recurring failure being the known `LearningProfileTests.Demo_seeder…` (counts
rows while other tests add them); `FeesTests` and `StudentAdmissionTests` each failed once in a full run and passed when
rerun (shared demo data, not investigated further); `tests/e2e/puppeteer/add-classes-flow.mjs` at 1440, 768 and 375 with an axe scan of the screen and both dialogs;
`hours-rule.mjs` and `daily-class-planner.mjs` updated and passing. Not run: the Playwright suite (its browser is not
installed on this machine). Not committed, not deployed.

Limits: the later-classes option follows one weekday of one weekly plan; classes booked one by one are changed one by
one. A teacher change does not check that the new teacher teaches the subject (the list shows subject teachers first).

### Change class: the subject too (2026-12-27, owner request)

Built: the Change dialog (Add classes ▸ Already booked, and the student's page) now changes everything about a booked
class in one save: subject (the student's subjects first, then every subject grouped by class), date, start time,
length and, for admins, the teacher; optionally for the later classes of the weekly plan. Picking a subject with exactly
one teacher fills that teacher in; a teacher who is not listed for the subject is said, not refused. Admins: any subject
in use; a teacher: only subjects she teaches. Server: `RescheduleSessionRequest.SubjectId`, `LearningSession.ChangeSubject`
(chapter cleared, a title that names the old subject follows the new one), history `ScheduleChangeType.SubjectChanged`
(enum stored as text: no migration), student and teacher told.

Verified locally: `ChangeClassTests` 7/7 (two new cases) and the other scheduling test classes pass; unit 341/341;
`add-classes-flow.mjs` (subject changed in the dialog, teacher filled in, later weekly class and title follow) and
`free-slot.mjs` pass in a browser. The full integration run (183 tests) was made between 20:00 and 24:00 UTC and had
3–5 failures: `MarketingTests` (2) and `DeletedPeopleTests` (1) fail at that hour on the previous commit too (they take
"today" in UTC while the institute's day has already changed), plus the known intermittent `StudentAdmissionTests`
duplicate and one `ClassChangeTests` case that passed when rerun. Not deployed.

### A time that became free (2026-12-26, owner request)

Built: when a class is cancelled or moved away, the screen says "This time is free now" and lists that teacher's other
classes of the day with "Move to …" (`Shared/FreeSlotDialog.razor`). Shown after Cancel or Change on the student's page
and on Add classes, after Reschedule or Cancel on the class page, and after a teacher or admin accepts a student's
request on Class change requests; a cancelled class that has not started keeps a "Move another class here" button on
its own page. Not offered when the class was cancelled as "Teacher absent" or "Holiday", when the teacher has approved
leave that day, or when no class of the day fits. The server decides what is offered (`GET /sessions/free-time`,
`SchedulingService.FreeTimeAsync`: admins any teacher, a teacher her own day; 403 otherwise) and says upfront when a
class is too long or its student has another class then. The move is `POST /sessions/{id}/move-to` (`MoveToAsync`): same
length, same teacher, the class keeps the time zone it was booked in; with "later weeks" the later classes of the weekly
plan with the same teacher follow (all or none). Otherwise the ordinary reschedule rules (clashes, hours, history,
notifications). "Move anyway" confirms only clashes that are on screen (later weeks' clashes are listed first). After a
move the time that class left is offered in turn. No schema change.

Independent review the same day found and fixed: a move (and any change typed in the viewer's own zone) rewrote the
class's time zone to the viewer's, so the student could be told the time in the mover's zone (a class now always keeps
its zone); accepting a student's request at the time the class already had answered "moved" and saved nothing (now
refused); "Move anyway" could confirm unseen clashes of later weeks; the offer appeared when the teacher was away and
when nothing fitted; later weeks could move another teacher's class; doubled or wrong messages and a tappable stale
list during a move; keyboard focus was left outside the dialog.

Verified locally: `FreeTimeTests` 5/5 and a new `ClassChangeTests` case; full runs unit 341/341 and integration 181/181;
`tests/e2e/puppeteer/free-slot.mjs` in a browser (admin cancels on the student's page and moves two classes in turn; a
whole weekly plan cancelled on the class page, busy student listed before "Move anyway", later weeks, reopened from the
cancelled class; class-page Reschedule; no offer for "Teacher absent"; a student's request accepted by the teacher on a
phone in India time, class zone unchanged) at 1440, 768 and 375 with axe scans of the dialog, no console errors or
failed requests; `add-classes-flow.mjs` passes.

Limits: only classes of the same teacher on the same day (of the asker's calendar) are offered, at their own length. A
time freed by moving a class (not cancelling) can only be filled from the dialog shown at that moment. Institute
holidays are not checked by the lookup (only the "Holiday" cancel reason). Notifications to the student name the time in
the class's zone, not the student's own. If the page behind the dialog fails to reload, the dialog closes with it.

## Play & learn (2026-12-22)

Built: student hub `/play` with brain questions (37 starter teasers and maths questions by class band, plus the
centre's own incl. video quizzes), Sudoku, word search, guess the word and chess against a server engine (three levels
each, one puzzle per game, level and day); stars, streaks, 11 badges, weekly leaderboard, prizes with requests; admin
rules (on/off, study first, minutes a day); `/play/manage` for teachers and the admin. Migration `AddPlayAndLearn`
(seven new tables, additive).

Verified locally (PostgreSQL 16): unit 338/338 (`PlayRulesTests` 23, `ChessTests` 79), `PlayTests` 7/7,
`tests/e2e/puppeteer/play-learn.mjs` 59 checks at 1440 and 375. Full integration run: 165/169; the four failures are
outside Play (see below). Not committed, not deployed.

Known, not caused by this work: `DeletedPeopleTests` (1) and `MarketingTests` (2) compare the UTC date with the
centre's date (Asia/Dubai) and fail between 20:00 and 24:00 UTC; `LearningProfileTests.Demo_seeder…` counts rows while
other tests add them (passed when rerun).

Limits: no starter video quizzes (videos are the centre's choice); guess the word accepts any letters (no
dictionary); chess promotion is always a queen; play time is counted while a game screen is open.

## HR & accounts (2026-12-22)

Built: fifth sign-in role `HrAccounts` (permissions `finance.manage`, `hr.manage`), team accounts (admin only), HR home,
leave (request, answer, record, cancel, notifications), monthly attendance figures, commissions (rules, automatic per
admitted lead, by hand, pay, undo, cancel), ad spend per campaign, money-only person pages; Fees, Salaries and Finance
opened to the role; tables `LeaveRequests`, `CommissionRules`, `Commissions` (migration `AddHrAccounts`).
Verified: `HrAccountsTests` (5) and `HrRulesTests` (6) passed on local PostgreSQL 16; `tests/e2e/puppeteer/hr-accounts.mjs`
passed (43 checks at 1440 and 375: every page, menu, refused pages, leave and commission through the screens).
Added the same day (owner request "add, edit, delete from both sides"): HR & accounts ▸ Expenses (`/hr/expenses`) for
the admin and the role, shared `ExpenseDialog`, office staff pay added up per name (`finance/staff-pay`), edit and delete
for commissions (`PUT`/`DELETE hr/commissions/{id}`), leave (`PUT`/`DELETE hr/leave/{id}`, `PUT me/leave/{id}` while
waiting) and campaign spend entries; all audited. Verified: `HrAccountsTests` (6), full integration suite 162/162 on the
second run (one intermittent failure on the first), unit 236/236, `hr-accounts.mjs` 60 checks. Not deployed.
Not built: payroll for office staff (pay is an expense in "Other staff pay" with the person's name, no amount-due
tracking), leave balances/entitlements, daily clock-in for office staff, payslips for commissions.
Not verified: PostgreSQL 18, accessibility scan of the new pages, live site.

## Branding (2026-12-22)

Built: BellMates brand (logos, Midnight Mint / Sea Glass colours, Poppins + DM Sans) as the built-in default; Admin ▸
Branding (`/admin/branding`: name and words, five picture slots, six colours with contrast checks, two fonts, live
preview); table `BrandProfiles` (migration `AddBranding`); public `GET /api/v1/public/brand` and brand pictures;
dynamic `/manifest.webmanifest` and `/offline.html`; brand name in emails and SMS.
Verified: `BrandingTests` (4) passed on local PostgreSQL 16; `tests/e2e/puppeteer/branding.mjs` passed (sign-in at
375/768/1440, editor, change → saved everywhere, manifest, offline page, visitor/teacher refused, brand restored).
Not verified: PostgreSQL 18, Playwright visual baselines (sign-in and offline pages changed on purpose), live site.
Known: a removed logo stays cached by the web app for up to 6 hours; people already signed in pick up the institute's
brand through the primary-institute lookup until they sign in again.

## Public website (2026-11-27)

Simplified 2026-11-29 (owner request): one class picker replaces the class card and subject tiles; comparison table,
hours planner and separate promises list removed; student-portal section now optional and off by default.

Extended 2026-11-29 (owner request: trust and SEO): teacher profile pages, privacy page, chapter list on subject pages,
hours planner, promises, contact block, canonical/Open Graph/JSON-LD, `robots.txt`, `sitemap.xml`, real 404s, admin
fields for all of it. No review/rating markup (search engines refuse self-published ratings) and no invented
testimonials. Demo data holds clearly labelled sample quotes only. `/` still goes to sign-in.

Redesigned 2026-11-29 (new layout, class picker, comparison and student-portal sections with admin switches, phone
contact bar). Re-verified: .NET 382/382 on PostgreSQL 16, format check, `website.mjs` clean; class picker checked with
sample classes injected into the page (demo data has one class).

Built: `/tuition/{code}` and `/tuition/{code}/{class}/{subject}` (server-rendered), Admin ▸ Website (text, pictures,
sections, teacher opt-in, live numbers, preview, publish), table `PublicSites` (migration `AddPublicWebsite`).
Verified: full .NET suite 382/382 against local PostgreSQL **16** (Docker was not responding, so not run on 18);
`tests/e2e/puppeteer/website.mjs` clean at 375/768/1440 on demo data. Not deployed. Not built: custom domain, showing
the site at `/`, sitemap, blog/news or study-material pages. Playwright suite not run.


### Blog (2026-12-27, owner request: SEO content that brings enquiries)

Admin ▸ Website ▸ **Blog**: write, publish, unpublish and delete articles (`SitePost`, migration `AddSitePosts`,
additive). Title, summary (search description), article text, topics, own address, optional picture; a "before you
publish" checklist; "Add starter articles" adds four general study/tuition articles as drafts. Public: "From our blog"
on the home page (three newest), `/tuition/{code}/blog`, one page per post with title, description, canonical address,
Open Graph article tags, `BlogPosting` + breadcrumb data, a call to enquire, links to matching class pages and "keep
reading"; posts are in `sitemap.xml` with their last change. "Blog" appears in the menu and footer only when a post is
published. Text is plain text with light formatting (`PostMarkup`: headings, lists, bold, links to https or own pages),
HTML-encoded first. Rules: admin only, audited, tenant-scoped; drafts, and every post of an unpublished website, answer
404, as do their pictures. The web server's live-connection message limit was raised to 128 KB so a long article can be
saved. Tests: `SitePostTests` (unit), two cases in `WebsiteTests`, `tests/e2e/puppeteer/website-blog.mjs` at
375/768/1440 with axe. Not built: scheduled publishing, categories/tag pages, an RSS feed, comments (by design), a
rich-text editor. A new or changed post can take up to 30 seconds to show (the site's page cache).

**Second pass (2026-12-27, "take it as far as it can go").** Lead capture and reach:
- **Enquiry form under every post** (when the website enquiry form is on): the usual enquiry, sent without leaving the
  page, carrying the post's address. The lead's "Asked about" starts `Blog: {address}`; the admin's post list shows
  **enquiries per post** (a count only). The demo dialog and `/enquire/{code}?from={address}` carry it too.
- **Topic pages** `/blog/topic/{topic}` worked out from the posts' topics (nothing stored), topic links under posts
  and on the list, "keep reading" by shared topics, list paging (12 a page, `?page=`), **RSS** at `/blog/feed.xml`.
- **Posts:** contents list with jump links (three or more `## ` headings), `> ` quotes, "Updated" date, WhatsApp /
  Facebook / email share links (plain links, no scripts).
- **Scheduling:** a publishing date (clock time at the institute). A later time publishes the post by itself then
  (public queries check the date; no job); an earlier one back-dates it. Not public before its time, pictures included.
- **Editor:** Write/Preview switch, search-result preview, one-click link to a class page, publishing date, eight
  starter articles (each 300+ words with a contents list).
- **More starter articles and reach (owner request 2026-12-27):** 16 more drafts, 24 in all, aimed at what families
  search for: CBSE Class 10 maths and science, ICSE Class 10, Kerala syllabus SSLC and Plus Two, Class 9, Class 12
  science, JEE/NEET with school, Indian students in the UAE/Saudi Arabia/Gulf, CBSE vs ICSE vs Kerala State, Malayalam
  or English, learning gaps, focus in online classes, English, exam stress, holiday plans and a ten-question parents'
  page. Sections open with a question and a direct answer. They state no results, prices, location or teaching language
  of the institute; the admin adds those before publishing. Every article shares a topic with another, so topic pages
  and "Keep reading" are never empty.
  - **Question data:** a post that is itself a list of questions and answers (three or more question headings, at
    least half of its "## " headings) carries them as schema.org `FAQPage` data (`PostMarkup.Faq`): only text the page
    shows, an over-long answer is left out, never cut. It helps engines read the page; it is not a special listing.
  - **`/llms.txt`:** a plain-text guide for AI assistants listing the published pages, classes and posts (same source
    as the sitemap; robots.txt allows it; cached five minutes). Typed text cannot start a heading or link in it.
  - **Publish drafts:** Admin ▸ Website ▸ Blog ▸ "Publish drafts" publishes the ticked drafts in one step: one a week
    (default), one every 3 days, or all today. Nothing is ticked to begin with; starter articles are listed in a
    suggested order (`StarterPosts.PublishOrder`) that the arrows change; dates are shown first. A draft that already
    has a date keeps it. `POST institution/website/posts/publish`: admin only, audited per post, at most two years
    ahead, refused whole (422) if any id is no longer a draft.
  - **Review pass:** a fresh review found and these were fixed: the "7 questions to ask" article produced question
    data with non-answers (its headings are now statements, and the rule above applies); a line implied parents see
    classes in the system; the exam-stress article lacked a same-day line for a child who talks of self-harm; sleep
    advice below the usual guidance; Class 9 science and JEE/NEET timing errors; topics that read as services
    ("ICSE tuition") are now subjects ("ICSE"); titles over 65 and summaries outside 110–160 characters; bulk publish
    re-dated posts and went out alphabetically. Left as they are: several articles share general exam advice, and
    the Kerala article covers SSLC and Plus Two in one page.
  - Checked by `SitePostTests` (24 valid posts, lengths, topics, questions, order, guide lines),
    `WebsiteTests.Drafts_are_published_together_or_a_few_days_apart` and `website-blog.mjs` (dialog at two widths,
    order and ticks, llms.txt, robots.txt, question data matches the page and is absent from an ordinary article).
Tests: `SitePostTests` and `EnquiryFieldsTests` (unit), `WebsiteTests` (scheduling), `MarketingTests` (enquiry counted
for the post), `website-blog.mjs`. Still not built: rich-text editor, pictures inside the text, comments (by design),
page-view counts.

**Review pass (2026-12-27, independent reviewer; no security hole or leak found).** Fixed: `?page=abc` no longer
fails a public page (read as text; not a number → 404 on the blog list, ignored elsewhere); an unknown post address
shows "not found" instead of the list and makes no API call (only addresses the site lists are asked for); numbered
lists continue across blank lines; bold and links together always give well-formed HTML and a `/\host` address is
not a link; heading ids carry `s-` so they cannot take a page id; dates are the institute's days (`TimeZoneId` on the
public site); "updated" is reported only when later than the publishing date; long addresses stay within 90
characters when numbered; a picture belongs to one place (a post's picture cannot be reused by another post or the
site); enquiries per post are counted from `Lead.SitePostId` (set by the server from a visible post's address;
follows a renamed post, survives its deletion as a plain lead) instead of parsed text; `SitePost.WordCount` is stored
so lists do not load every article (migration `AddSitePostWordsAndLeadPost`, additive, back-fills counts); the editor
asks before leaving unsaved work (All posts, other tabs, closing the page); a topic with one post is `noindex,follow`;
structured data names the blog on every blog page. Left as is: the 128 KB live-connection limit applies to all
signed-in pages; two lists of the same kind separated only by a blank line join into one; the web layer (routes,
status codes, feed, sitemap) is covered by the Puppeteer script, not by CI.

## Product direction change (2026-11-04) — institute operating workflow

The owner supplied the institute's real operating model (admin-created students only, prepaid learning-hour packages usable across subjects, diagnostic tests / self-reported weak subjects, per-subject teacher allocation, class reports with reference videos, book PDF/PPT → AI-proposed chapters with teacher review, teacher student-360 view). It is recorded in `CLAUDE.md` addendum sections A–O and `Student_Sync_Institute_Workflow_Master_Prompt.md`.

| Change | Status | Verification |
|---|---|---|
| Audit, gap analysis and 11-slice plan: `docs/INSTITUTE_WORKFLOW_GAP_ANALYSIS.md` | Done | Build 0 errors; unit 106/106; integration and E2E baselines recorded there |
| 20 project skills under `.claude/skills/` (CLAUDE.md section O2) | Done | Each `SKILL.md` re-read after creation; see the gap analysis for the list |
| Flutter mobile app parked (2026-11-04): CI job commented out, docs and skills mark it out of scope, code untouched in `mobile/student_sync` | Done | `git diff` reviewed; .NET build unaffected (the Flutter project was never part of the solution) |
| Web/PWA matches the mobile app on phones and tablets (2026-11-04, owner request): floating four-tab bar per role, page title + bell + avatar app bar, Messages in the drawer with unread count, mobile FAB for *Ask a doubt*, student assignment/exam cards (`AssignmentCard`, `ExamCard`) on Learning, `/assignments`, `/exams`, home and class page, student home greeting header, password eye on sign-in, staff *Classes* page title. Desktop unchanged | Done | Puppeteer `shell-mobile.mjs` (student/teacher/admin × 375/768/1024/1440: bar only below 1024, correct tab selected, no overflow, 0 console errors/failed requests) and `learning-login.mjs`; screenshots inspected; Playwright suite — see below |
| Puppeteer (`puppeteer-core` + system Chrome, dev-only) in `tests/e2e/puppeteer/`; Playwright suite retained | Done | Smoke script run; see `tests/e2e/puppeteer/README.md` |
| **Slice 1 — admin-only accounts** (owner confirmed 2026-11-04): self-registration removed (`/auth/register`, `/auth/registration`, `/students/registrations*`, `Register.razor`, `Registrations.razor`, menu entry, `PersonStatus.PendingApproval` → `Suspended`, `NotificationType.RegistrationReceived`, `Registration` config, Flutter register screen/route/API model — minimal Flutter edits so the parked app still compiles); admin password reset (`POST /students/{id}/password-reset`, `/teachers/{id}/password-reset` → one-time temporary password, forced change, every session signed out, audited without the value) with a *Reset password* button on the edit dialogs; sign-in no longer races when two devices sign in at once (sign-in bookkeeping is a direct column update) | Done | Migration `AdminOnlyAccountsAndLearningProfile` (maps pending rows to Inactive, removes their notifications). Unit 113/113. Integration 53/53 (new: no public registration + teacher cannot create students; admin reset → old password and refresh token rejected, temp password must be changed, audit has no secret). Puppeteer: sign-in without register link, `/register` → 404, desktop + 375 px, no console errors. Flutter: `flutter analyze` clean, `flutter test` 80/80 |
| **Slice 2 — student academic profile**: `Curriculum` (syllabus) catalogue with admin *Academics ▸ Syllabi* tab (`/academics/curricula`); `Student.CurriculumId` + `AcademicYearId` on create/edit and the profile header; `StudentLearningNeed` (weak subject, optional chapter, source Student / Parent-via-admin / Admin / Teacher / Diagnostic, note, resolve with reason, history kept) and `StudentNote` (Goal shown to the student, Observation staff-only); staff panels on the student profile (admins and teachers of the student); student page `/learning-plan` (syllabus, goals, add/withdraw own weak subjects) linked from Profile and the side menu; permissions `learning_needs.manage` / `learning_needs.self`; `seed-demo` adds NCERT + Kerala State curricula, every demo student's syllabus/year, three fictional needs and a goal + observation for Aisha | Done (web; Flutter parked) | Integration 4 new tests: curricula CRUD + duplicate code; student self-reports only from own subjects, source forced to Student, chapter must belong to the subject, may withdraw own but not parent-reported needs, staff endpoints 403; teacher sees/records only for students they teach (404 otherwise), other institution 404, resolve with note leaves history, observations never reach the student, delete rules; seeder run twice without duplicates (also on the dev DB: 23 changes then none). Puppeteer (`tests/e2e/puppeteer/learning-profile.mjs`): admin records a weak subject and a goal, student sees the goal and adds/removes a subject, resolve dialog, at 1440 and 375 px, 0 console errors, 0 px overflow; keyboard pass on `/learning-plan` recorded. Playwright: `/learning-plan` and `/admin/students` added to the overflow and axe lists; two new journeys |
| **Slice 3 — diagnostic assessment**: `Exam.Purpose` (Regular / Diagnostic) with class and syllabus metadata, built from the question bank across subjects and assignable to chosen students; an admin names the teacher who runs it; **paper / OMR-style entry** (`POST /exams/{id}/paper-attempts`, Idempotency-Key honoured) creates a submitted, marked attempt with `EntryMode = PaperEntered`; **breakdown** per subject and chapter (`GET /attempts/{id}/breakdown`, below 50 % = needs attention, unmarked rows pending, already-open needs shown); staff **record chosen rows as learning needs** with source Diagnostic (`POST /attempts/{id}/learning-needs`, duplicates skipped); **question images** (`FilePurpose.QuestionImage`, private links for subject staff and the exam's students) and chapters on questions; web: editor purpose/metadata/teacher/student picker, *Enter paper answers* page, breakdown + *Record as weak areas* on the result page, *Diagnostic assessments* card on the student profile with *New diagnostic*; teachers who run a published exam/diagnostic for a student may see that student (`AccessPolicy.StudentsTaughtBy`); `seed-demo` adds a Class 10 entry diagnostic with Hiro's paper attempt | Done (web; Flutter parked) | Migration `DiagnosticAssessments` (existing rows default to Regular / Digital). Unit 116/116 (3 new breakdown tests). Integration: admin builds a diagnostic (missing teacher → 400), draft refuses paper entry (422), other teacher 404, student 403, replay with Idempotency-Key returns the same attempt, second entry `no_attempts_left`, breakdown flags the weak chapter (student 404 before release, visible after, no record button), recording creates one Diagnostic need and skips repeats, foreign subject 400, student cannot withdraw it, hand-typed Diagnostic source 400; question image upload/claim/link rules; seeded diagnostic checks. Puppeteer (`tests/e2e/puppeteer/diagnostic.mjs`) at 1440 and 375 px — see the run notes below |
| Slices 4–11 (hour packages → hardening) | Not started | See plan |

## Product direction change (2026-11-01)

The owner decided Student Sync is for **one institute only** (not white-label SaaS), with admin, teacher and student roles. Changes so far:

| Change | Status | Verification |
|---|---|---|
| Grouped side menu with sub-menus for every role; docked from 1024 px, drawer below; desktop no longer shows a stray menu button | Done | Playwright: menu groups/active link at 1440/1024/375 px; E2E "side menu groups open and lead to their pages" |
| Sign-in without "Institution code"; "Register for an account" link | Done | E2E + visual baseline updated (reviewed) |
| Pre-recorded class videos: attach to any class; unlock automatically *before* (0 min–14 days before start) or *after* (0 min–14 days after end) the live class; teacher/admin can force *Unlocked*, *Locked* or back to *Automatic*; once unlocked it stays unlocked if the class is moved | Done | Unit: 7 unlock-rule tests. Integration: locked video gives no file and no playback link, teacher unlock/relock, other students/institutions get 404, invalid offset/non-video rejected. Browser: upload, locked → unlocked → played a real MP4 → relocked, on desktop and 375 px |
| Students' calendar: month view by default; compact month grid with dots on phones, tap a day to list its classes | Done | E2E calendar + axe (calendar ARIA/contrast issues fixed) + overflow at 375 px |
| Online student registration with admin approval (`/register`, *People ▸ Registrations*); duplicate emails are not revealed; rejected requests are deleted so the person can re-apply | Done | Integration: pending sign-in refused with clear message, approve/reject, tenant scoping, duplicate email, weak password. E2E: register → pending → admin approves → student signs in |
| Parent role switched off (2026-11) | Superseded 2026-12-29 by the parent portal: admin-created, read-only, own child only | `FamilyTests`, `family.mjs` |
| Flutter app (2026-11-02): month calendar on My Classes/Classes (students open on it); pre-recorded videos on the class page, under Learning (students) and from Classes (teachers) with lock badges, Watch/Preview and the teacher's Access menu; `/register` student application; sign-in without the institution-code button and with a Register link | Done | `flutter analyze` clean; `flutter test` 65/65 (12 new: video parsing/labels/lock UI/teacher unlock request, calendar grid/day grouping/DST bounds/day tap, registration redirect/validation/submission/closed state). On-device walkthrough on the iOS simulator passed: calendar, Videos tab, playback of a real MP4, locked video, teacher videos, registration form, parent refused. Uploads stay web-only |
| Flutter branding and design (2026-11-02): Student Sync launcher icons (iOS, Android legacy + adaptive/themed), navy launch screens, brand mark on start-up/home screens, redesigned sign-in and registration (brand hero, live password checklist, "what happens next"), smooth transitions (fade between replaced screens, fading tab switches, mark glides from start-up to sign-in) | Done | `flutter analyze` clean; `flutter test` 68/68; simulator walkthrough passed every student/teacher/parent step (the final admin step hit a moment when the local SQL Server container had crashed and was restarting); home-screen icon and sign-in → register screens checked on the iOS simulator. Android icons/launch not yet seen on a device (Android build not run) |
| Flutter UI refresh (2026-11-02): four-tab floating frosted bottom bar per role (student Home/Classes/Learning/Doubts; teacher Home/Classes/Students/Tasks with *To do* + *Doubts*); Profile moved to an avatar in every tab's top bar; Lucide icons app-wide (`lucide_icons_flutter`); gradient next-class hero, greeting header and quick actions on both homes; softer cards, date-block session cards, filled inputs, pill tabs/segmented controls, skeleton loading, redesigned empty/error states and profile (DESIGN.md §9) | Done | `flutter analyze` clean; `flutter test` 69/69 (1 new: avatar initials); simulator walkthrough on iPhone 17 Pro passed every step (student, one-to-one student, teacher incl. Tasks ▸ Doubts, parent refused, admin portal). Found and fixed on device: the Ask-a-doubt button sat under the floating bar; demo name suffixes leaked into avatar initials. Screenshots of this run were not copied into `docs/screenshots/` (still the previous design). Android not run |
| Flutter single-page screens (2026-11-02): class details, Learning, Doubts and teacher Tasks show everything as sections on one scrolling page (no sub-tabs; empty sections hidden; `?tab=` scrolls to the section); Doubts grouped Open / Answered & closed instead of an Open/All toggle; fully rounded sliding pill switch (`SsSegmented`) replaces Material segmented buttons | Done | `flutter analyze` clean; `flutter test` 71/71 (2 new: open-doubt grouping, pill switch selection/semantics); simulator walkthrough passed every step. The SQL Server container crashed twice during runs (amd64 emulation) and was re-run after it restarted |
| Flutter photo-led redesign (2026-11-02): profile photos everywhere (teacher photos on class cards, hero and "Your teachers" grid; student photos for their teachers; change/remove own photo from Profile via camera or library), real class cover photos per subject, splash with turning brand mark, three first-run welcome slides, unDraw illustrations for empty/search/offline/error/no-access/404, reference-style navy pill bottom bar, shortcut chips, photo carousels, class-details cover header | Done | `flutter analyze` clean; `flutter test` 74/74 (3 new: welcome redirect, welcome flag, class covers); full simulator walkthrough passed (welcome → student → one-to-one student → teacher → parent refused → admin). The dev SQL Server container (amd64 emulation) crashed several times during runs; runs were repeated after it restarted. Photo upload from the device camera/library not exercised on the simulator (no automation for the system picker); Android not run |
| Flutter subjects & syllabus (2026-11-03): student tab "Subjects" (replaces the flat class list) — one photo card per subject with teachers, syllabus progress and next class; subject page with chapter/class/video counts, next class and the syllabus in chapter order (status markers; each chapter expands to its live classes and its videos/recordings, the chapter being taught opens by itself); timetable (calendar/upcoming/past) moved behind a calendar button and Home's Timetable shortcut; Learning back to pill tabs (Assignments · Exams · Videos) | Done | `flutter analyze` clean; `flutter test` 75/75 (new: syllabus parsing, subject-first cover choice; fixed a calendar test that failed between 20:00–24:00 UTC); full simulator walkthrough passed incl. Subjects → Mathematics syllabus → play a chapter video. Uses `GET /my/subjects` and `/my/subjects/{id}` |
| Flutter NCERT curriculum (2026-11-03): Subjects grouped Core / Languages (with slot, e.g. Second language) / Additional; subject page tabs Videos · Classes (Upcoming / Past switch) · Syllabus; hourly Timetable (week strip + day agenda, Day/Month) and *Today's timetable* on Home; class page shows that class's notes and assignments first; teachers add a note or assignment after the class ends and upload a video (MP4/MOV/WebM, streamed, unlock rule) any time; My progress moved to Profile; Join only shown from 15 min before a class; welcome slides without the register button; new covers for social sciences, commerce and languages | Done | `flutter analyze` clean; `flutter test` 78/78 (new: subject kinds, timetable colour, join timing, cover mapping); full simulator walkthrough passed (welcome → student subjects/timetable/past class → profile progress → teacher → parent refused → admin). Teacher note/assignment/video forms and the video picker were not exercised on the simulator (system picker can't be automated); Android not run |
| Profile photos (2026-11-02): everyone can add/change/remove their own photo on *Profile* (optional for students); admins manage teachers' and students' photos from the edit dialogs; photo in the top bar. JPEG/PNG ≤ 5 MB, metadata (EXIF/GPS, text chunks) stripped before storage. API adds `photoUrl` to `CurrentUserDto`/`TeacherDto`/`StudentDto` and `teacherPhotoUrl` to session list/detail DTOs (incl. dashboards); student photos only reach the student, admins and their teachers. Migration `ProfilePhotos`. Demo staff accounts seeded with photos (students none) | Done | Unit: 9 stripper tests (JPEG EXIF/XMP/IPTC/COM removed with image segments byte-identical, progressive scans, PNG tEXt/eXIf/iTXt/zTXt/tIME removed, trailers dropped, malformed rejected). Integration: own upload/replace/remove + GPS stripped in the served file, wrong type/bad signature/malformed/>5 MB → 400 `file`, admin sets teacher photo → student sees `teacherPhotoUrl` on list/detail/dashboard, audited; teacher → 403, other institution → 404; another student/other institution cannot get a student's photo link; generic `/files` refuses `Avatar`; seeder idempotent. Browser (Chrome, desktop + 375 px): upload/remove on Profile with top-bar update, client-side type check, admin teacher/student dialogs, no console errors. Live dev API checked. Flutter side is a separate change |
| Student subjects & syllabus API (2026-11-02): `GET /api/v1/my/subjects` (subjects with teachers, chapter/class/video progress and next class) and `GET /api/v1/my/subjects/{id}` (whole syllabus in chapter order with each chapter's status, classes, pre-recorded videos and available recordings, plus an "Other classes" group), limited to the caller's visible classes; `seed-demo` now ensures a 3–5 chapter fictional syllabus for each Horizon demo subject (idempotent, keeps existing chapters and ids) | Done (API only; web/Flutter screens not part of this change) | Unit: 8 chapter-status cases. Integration (7 new, 42/42 pass): batch student's subjects, order and syllabus incl. not-scheduled chapters and cancelled classes; completed vs upcoming chapter; locked video has no `fileId` for the student but has one for the teacher, manual unlock shows; "Other classes" group; 404 for a subject without the caller's classes; other institution sees none; teacher only own subject; super admin 403. `seed-demo` run twice on the dev DB (12 chapters added, 5 re-ordered, then no changes). Live dev API checked with curl as aisha and fatima |
| CBSE / NCERT curriculum (2026-11-03): subject kinds (Core / LanguageOption with a choice group / Additional) and per-student `StudentSubject` rows (migration `CurriculumSubjects`); `GET/PUT /api/v1/students/{id}/subjects` (admin, audited, one transaction, validated); `/my/subjects` now lists a student's curriculum (core + chosen languages + assigned extras, also without classes) and teachers' assigned subjects, with `kind`/`group`; subject form Kind/Choice group and a student-profile Subjects panel on the web; `.mov` (video/quicktime) accepted for class videos and recordings; `seed-demo` adds Classes 1–12 (NCERT core subjects, Hindi/Malayalam/Arabic/French choice groups, 11–12 streams), Class 10 NCERT chapters, teacher Meera Nair, the demo students' enrolment/languages/extras and an hourly Class 10 timetable | Done (Flutter not changed) | Unit: 77/77 (7 new: curriculum rule, kinds, choice-group validation). Integration: 49/49 (7 new curriculum tests; MySubjects tests updated). Migration applied and `seed-demo` run twice on the dev DB (400 changes, then none). Live dev API checked as aisha (subjects, syllabus, today's timetable). Web checked headless in system Chrome at 1440 px and 375 px (save/reload/revert of languages and extras, subject form), no console or network errors |
| Still multi-tenant underneath (tenant filters, isolation tests unchanged); super-admin/plans area still present | Deferred | Removal of the platform area, parent screens/code and Flutter parent flows is a follow-up |

## Summary

| Area | Status | Verification |
|---|---|---|
| Solution, Clean Architecture modular monolith (.NET 10) | Done | Builds with 0 errors; `dotnet format` clean |
| SQL Server 2022 schema (78 tables, 47 unique indexes, 13 check constraints) | Replaced 2026-11-15 | See the PostgreSQL row; SQL Server migrations remain in git history |
| PostgreSQL 18 (owner decision 2026-11-15): Npgsql EF Core 10.0.3, Hangfire.PostgreSql 1.21.1, one reviewed `InitialPostgreSql` migration (88 tables, 267 indexes, 52 unique, 18 check constraints, 243 foreign keys — same model as SQL Server), `xmin` row versions, case-insensitive search/duplicate checks, `NULLS NOT DISTINCT` for the two indexes that relied on SQL Server NULL equality, unique violation 23505 → 409; live data moved from Azure SQL and verified row by row | Done | 138 unit, 80/81 integration (the 1 failure is pre-existing, see below), new `PostgreSqlBehaviourTests` (4), Puppeteer journeys on a PostgreSQL stack at 375/768/1440 |
| Multi-tenancy (query filters, tenant stamping, cross-tenant write guard) | Done | Integration: other institution gets 404 for sessions/attendance/notes/students/doubts; cross-tenant IDs rejected; DB-level guard test; E2E URL test |
| Authentication (Identity, JWT, rotating refresh, lockout, temporary-password gate) | Done | Integration: generic login errors, refresh reuse detection, password-change gate; E2E sign-in/out per role |
| Roles & permissions (super admin, admin, teacher, student, parent) | Done | Integration + E2E role-restriction tests |
| Academic management (years, terms, grades, courses, subjects, chapters, topics, teacher assignment, enrolments) | Done | Browser-checked admin pages; API via demo seed |
| Batches, private arrangements (one-to-one, private group) | Done | Seeded; browser-checked |
| Scheduling: all four teaching modes, recurrence, DST-safe conversion, holidays, conflicts, reschedule/cancel with history, participants | Done | Unit (DST gap/overlap, recurrence, shape rules); integration (1:1 without batch, ad hoc group without batch, teacher double-booking blocked, batch requires batch, DST series, no duplicate occurrences); E2E admin schedules 1:1 |
| Session hub (overview, attendance, notes, materials, recordings, work, AI, consent, history), class preparation agenda | Done | Integration (attendance for one student); E2E attendance; screenshots |
| Attendance | Done | Integration + E2E |
| Notes (Markdown, sanitised HTML, KaTeX formulas, draft/publish, teacher-only) | Done | Browser-checked |
| Files: private storage, type/size/magic-number checks, short-lived user-bound links, plan storage limit | Done | Integration: authorised link works, forged token 403, other student 404, mismatched content rejected |
| Recordings (consent-gated upload, retention job, resume progress) | Done | Consent gate covered for transcripts; recording upload path compiled and UI checked but **not** exercised with a real video file |
| Assignments (recipients via session/batch/students, attachments, drafts, submit, late/resubmission rules, grading, return for corrections, reminders) | Done | Unit rules; integration end-to-end incl. parent view |
| Exams & question bank (8 question types, timed attempts, autosave, server deadline, idempotent submit, auto/manual grading, release results, auto-finalise job) | Done | Unit grading; integration attempt/autosave/idempotent submit/answer keys hidden |
| Doubt Centre (attachments, routing, status machine, replies, student confirmation, automatic follow-up into next session agenda, no duplicate reminders) | Done | Unit transitions; integration full flow incl. follow-up run twice; E2E ask doubt |
| Messaging (permission-based contacts, direct conversations, unread counts, real-time) & announcements | Done | Browser-checked; not covered by automated tests |
| Tuition-centre flow (2026-11-12): one-page *Add classes* with per-day subject/teacher weekly plans (`POST /sessions/batch[/check]`, all-or-nothing, overlap check), UAE/student time-zone choice, teacher "New classes for you" notification; teacher profile (subjects incl. whole-subject pick, qualifications, phone, experience, languages, joined; migration `TeacherProfileDetails`); student admission page (contact, guardian, class/syllabus, centre tuition subjects via `POST /academics/centre-subjects`, last school result with marks and PDF/photo report, joining date, goal; migration `StudentAdmissionAndSchoolReports`; `GET/POST/DELETE /students/{id}/school-reports`, file purpose `SchoolReport`) | Done (fees/hour packages and the student 360 overview still to do) | Integration: WeeklyPlanTests 3, TeacherProfileTests 2, StudentAdmissionTests 2, teacher read of student subjects 1 — all pass; 125 unit tests pass. Puppeteer: `daily-class-planner.mjs` (Hafiz-style 20-class week, India-time summary), `teacher-profile.mjs`, `admission.mjs` at 375/768/1440, no console errors (missing local profile-photo files excluded). Full integration suite: `MySubjectsTests.Classes_without_a_chapter…` fails because the earlier one-to-one-only rule rejects its group session (test needs updating); `LearningProfileTests` seeder count and a SQL TLS handshake failed once in the parallel run and pass alone |
| Notifications (in-app, dedupe, SignalR push, preferences, quiet hours, email via SMTP, delivery records) | Done | Unit quiet hours; integration dedupe; real SMTP delivery to Mailpit verified manually (not an automated test) |
| AI Class Assistant (consent & policy gates, transcript upload/parse/correct, idempotent jobs, structured output validation, retries, name redaction, review/edit/version/approve/reject/publish, student assistant over approved notes, usage & quota) | Done, **provider inactive** | Unit: approval gate, parsing/validation, redaction; integration: consent required, blocked without provider, cannot publish unapproved, students can't open drafts, publish makes note visible. **No live Claude call has been made** (no API key configured; paid use needs approval) |
| Dashboards (admin, teacher, student, parent, platform) from live data | Done | Integration + E2E + screenshots |
| Progress (evidence-based metrics with explanations) & institution reports + CSV | Done | Browser-checked |
| SaaS administration (institutions, plans, features, subscriptions + history, usage limits, suspension, audit) | Done | Integration (super admin isolation); browser-checked |
| Web app: design system, responsive shell, all role screens, loading/empty/error/forbidden states | Done | 27 Playwright tests pass incl. axe WCAG 2.1 AA (5 pages) and 375 px overflow checks (4 pages); screenshots reviewed at 375/768/1440 |
| PWA (manifest, icons, service worker for static assets, offline page with explicitly saved notes; 2026-11-06: in-app install banner on the sign-in page and the shell, manifest `id` and icon purposes, iOS home-screen title) | Done | Chrome reports no manifest or installability errors on the hosted site and fires `beforeinstallprompt`. `puppeteer/install-banner.mjs` (38 checks) at 375/768/1440: hidden until installable, Install calls the browser prompt, *Not now* remembered 14 days, iPhone shows the Share steps, hidden in standalone, keyboard focus, touch targets, no overflow, axe clean on the sign-in page and student dashboard, no console errors. Playwright visual baselines unchanged. **Not** verified: a real install on an Android or iOS device; offline behaviour |
| Stay signed in (2026-11-06): *Keep me signed in* on the sign-in page (ticked by default; choice kept after a failed attempt) gives a persistent HttpOnly/SameSite=Lax cookie sliding for `Sessions:PersistentDays` (30); unticked = browser-session cookie. Web session store encrypted with Data Protection and kept on disk (`FileDistributedCache`, `Sessions:StorePath`, `websessions` volume) so restarts and deploys keep people signed in | Done | Unit: 9 `FileDistributedCacheTests` (restart survival, expiry, relative/no expiry, sliding refused, atomic overwrite, remove, key never on disk, truncated file, hourly sweep). Puppeteer `session-persistence.mjs` (26 checks, local stack): option ticked by default with hint, 44 px on phones, keyboard order, axe clean at 1440/375; cookie persistent ~30 days, HttpOnly, Lax; stored session has no readable tokens; still signed in after closing the browser **and** after restarting the web server, dashboard data loads; sign-out removes cookie and stored session and an old copied cookie no longer works; unticked = session cookie, signed out after closing the browser. Same check against the old in-memory store fails the restart step. Sign-in visual baselines updated for the new option; full Playwright suite 60 passed. **Not** verified with a real sign-in on the hosted site (no test account there) |
| Localisation (English; Arabic RTL and Malayalam for shell/navigation) | Partial | Navigation strings translated; page content is English only |
| Flutter mobile app — **parked 2026-11-04** (owner decision: web + PWA only this phase; CI job commented out, code unchanged, not maintained) | Done as of 2026-11-02, then parked | 65 tests pass; iOS simulator walkthrough against the live API passes (2026-11-02); Android debug build **not re-run** after the 2026-11-02 changes (the machine ran out of disk space) — see "Mobile" |
| Phone layout pass 2 and admin integrations (2026-11-15): phone type scale; compact people lists; Classes/Reports/filters tidy at 360 px; branded reconnect box that resumes or reloads by itself (10-minute session retention; the scoped stylesheet that was never loaded is gone); Settings ▸ Integrations — institute SMTP (used for all notification email), SMS via Twilio or MSG91, payments via Razorpay or Stripe, encrypted write-only secrets, real test/verify calls, throttled; India/UAE region presets; ₹ with Indian grouping | Done | `IntegrationSettingsTests` (6), test email delivered to Mailpit, Razorpay rejection of fake keys shown as failed, audit at 360/375/768/1440 px with no overflow, axe clean at 375 px. SMS and payment providers verified against stubs only (no real accounts); MSG91 request shape follows its docs (template sent as `template_id` and `flow_id`). Online payment checkout and SMS reminders are not built yet |
| Hours, pay and catalogue (2026-11-16, owner notes): attendance and hours attended/missed for students and teachers (this month / all time); cancel reasons (teacher absent / student absent / holiday / other); per-student fee rate (prices packages); per-teacher pay rates from a date, salary earned/paid/due and payments (void, never edit); teacher profile page; student profile hours, subjects & teachers, calendar; Subjects page; Reports money/hours/subjects; dashboard subjects and hours; default catalogue NCERT / Kerala State / ICSE × Classes 1–12 with subjects and the current academic year (button on Academics; automatic for new institutes) | Done | Unit `TeacherPayAndCatalogueTests` (pay rules, class-name matching); integration `HoursAndPayTests` (5: pay by day rate, payments/void, teacher/student/other-institute access, student hours with cancel reasons, student rate admin-only, report money, catalogue idempotent and isolated); UI walked at 360 and 1440 px with no overflow or console errors. Migration `TeacherPayRatesAndAttendanceHours` is additive. Calendar day buttons are 39×44 px at 360 px (cell width). |
| Easy adding and attendance (2026-11-16, owner request): one-tap quick attendance on teacher Home and Tasks; Academics "Add a class" (class + syllabus → suggested subjects → one save, `GET academics/catalogue/suggest`, `POST academics/catalogue/classes`, idempotent, adds only missing subjects); simpler Add teacher (subject chips by name with filter, optional pay per hour, details collapsed; per-teacher subject cap raised 50 → 400 so whole subjects across the catalogue fit); simpler admission (optional fee per hour, optional sections collapsed) | Done | Integration `QuickClassTests` (2: suggest/create/re-save adds only missing, validation, teacher/student 403, other institute 400); Puppeteer `easy-flows.mjs`, `teacher-profile.mjs`, `admission.mjs` pass at 375/768/1440 with no console errors or failed requests; 360 px audit of every admin and teacher screen: no overflow; Playwright 63 passed / 2 skipped. |
| Automations (2026-11-17, owner request): Settings ▸ Automations; SMS outbox (Twilio/MSG91, guardian-first, dedupe, quiet hours 21:00–08:00, retries, masked log); attendance nudge + morning escalation; absence SMS and frequent-absence flag; evening timetable; class-day SMS; timetable running out; low-hours alert; fee reminders (before/today/late, optional SMS and payment link); online payment links (Razorpay Payment Links / Stripe Payment Links) recorded only after the server confirms with the gateway (signed webhook or 15-minute check); fee receipts and salary slips (printable); Fees ▸ Salaries with one-tap Mark paid; admin morning summary; month-end report and salaries; monthly progress reports (teacher sends); holiday clean-up (cancel/move); AI notes draft started on transcript upload; job-failure alerts; weekly backup restore test; optional GitHub deploy workflow | Done | Unit `AutomationRulesTests` (36: phone numbers, reminder stages, quiet hours, Razorpay/Stripe signatures, money text, receipt numbers); integration `AutomationTests` (9: settings admin-only/per institute, daily tasks once per day, SMS to guardian once via stubbed Twilio, overlapping SMS runs send once and a corrected absence is not sent, online payment once from signed webhook only + receipt isolation + Online not typable, a hand payment closes the old link and a late online payment is kept and flagged, failure alerts stay inside the institute, salaries/progress-report access, holiday clean-up); independent code review findings fixed (link lifecycle, one open link per package, SMS claim-before-send, per-task isolation, tenant-scoped alerts, salary double-pay guard, webhook rate limit); Puppeteer `automations.mjs` plus fees/admission/easy-flows re-run; 360 px audit of all admin/teacher screens incl. new ones: no overflow; Playwright 63 passed. Not exercised against real Twilio/MSG91/Razorpay/Stripe accounts (stubbed); MSG91 needs a DLT template with one variable. Migration `Automations` is additive (5 new tables). |
| Classes must fit prepaid hours (2026-11-17, owner decision): free hours = added − used − booked; enforced for new classes, weekly plans, adding a student and longer reschedules; Add classes shows the shortfall with "Book only the first N classes" and "Add hours"; "Sell" renamed "Add hours"; payment-link screens removed for this phase (gateway kept for the parents module); demo students get a fictional 200 h package | Done | Integration `HoursRuleTests` (2: no hours blocks booking; free hours, fit count, refusal on create/add/longer reschedule, freed again by adding hours); fees, weekly-plan and admission tests now add hours first; Puppeteer `hours-rule.mjs`, `daily-class-planner.mjs`, `fees.mjs`, `automations.mjs`; Playwright 63 passed. |
| Show/hide password everywhere; 6-character passwords (common ones refused); student home "Your teachers" with next classes; postpone/reschedule requests answered by the teacher (accept moves the class through the normal reschedule rules) (2026-11-17, owner request) | Done | Integration `ClassChangeTests` (4: student sees teachers + next classes; reschedule request → only that teacher/admin sees and answers, accept moves the class, student told; postpone withdraw/decline keeps the class; 6-character passwords, common ones and own email name refused); full integration 107/109 (2 known pre-existing failures); unit 190; Puppeteer `class-requests.mjs` (eye buttons, 6-char password, Your teachers, request, teacher accepts); 360 px audit clean; Playwright 63 passed (unread badge contrast fixed). Migration `ClassChangeRequests` adds one table. |
| Academics edit/remove + automatic codes + tidy names (2026-11-17, owner request): remove for classes, syllabi, courses (with their unused subjects), subjects and academic years — refused with the reason when in use; codes generated for new syllabi/courses/subjects; class order automatic; tidy ("1", "2", "+1" → "Class 1/2/11"; standard syllabus names) via Load default catalogue and the `load-catalogue` command | Done | Unit `CatalogueCodeTests` (12); integration `CatalogueEditTests` (2: automatic codes kept on edit; unused entries removed, used ones refused with the reason, teachers 403, other institute 404); full integration 109/111 (2 known); Puppeteer `academics-edit.mjs`; 360 px audit clean; Playwright 63. |
| Admission & academics by class/syllabus; Students by class (2026-11-17, owner request): admission subjects limited to the chosen class and syllabus (tick list, add a subject to that class); Subjects page add/edit/remove; Academics Courses tab picks syllabus → class and lists only that class's subjects; Add subject is syllabus → class → name (no kind/choice group); "Standard syllabi and classes" explained; Reports ▸ Students by class (`GET reports/students?academicYearId=`, admins only) | Done | Integration `StudentNumbersTests` (counts by class/syllabus/year, year filter, teacher/student 403, other institute sees none) and `CatalogueEditTests` pass; full integration 111/112 (only the known `MySubjectsTests` group-session failure); unit 202; Puppeteer `admission.mjs`, `subjects-edit.mjs`, `academics-edit.mjs`, `academics-courses.mjs` pass; 375 px audit clean for every page (audit now ignores closed `<details>` content); Playwright 63 passed / 2 skipped. No migration. |
| Admin delete + fee plans (2026-11-23, owner request): delete students and teachers (permanent when nothing is recorded; otherwise archived — sign-in blocked, hidden from lists, history kept, restorable; refused while upcoming classes exist); lists default to non-archived with an Archived filter (teachers page got a status filter); Fees ▸ Fee plans CRUD (hours, price, per-hour, optional class/syllabus, offered on/off) offered as one-tap picks in Add hours for the plans that fit the student; edit an active package (price never below what was paid); remove a teacher pay rate | Done | Integration `AdminCrudTests` (8: permanent delete, archive with fees kept + restore, upcoming-class refusal for student and teacher, teacher who taught archived, admin-only + other institution 404, fee-plan CRUD/filtering/validation/isolation, package edit rules, rate removal); full integration run 118/120 (see test results); Puppeteer `admin-crud.mjs` at 375/768/1440: no overflow, no console errors or failed requests. Migration `FeePlans` is additive (1 table). Archived students who still owe fees are not on Fees due (existing rule: active students only). |
| Edit/delete for the rest of the admin panel (2026-11-23, owner request "all the CRUD"): chapters and topics (rename, remove — refused with the reason while classes, questions, materials, doubts or weak-subject notes use a chapter), academic terms (edit with overlap/in-year checks, remove), holidays (edit), announcements (edit text/title, delete — admin any, teacher own), assignments (delete until someone hands in), exams (delete until someone attempts), doubts (admin-only delete with replies/history; agenda items unlinked) | Done | Integration `AdminCrudMoreTests` (6) incl. role 403/404 and other-institution 404; Puppeteer `admin-crud-more.mjs` at 375/768/1440: no overflow, no console errors or failed requests. No schema change. |
| Remaining admin gaps (2026-11-24): archived/inactive students who still owe money stay on Fees due with their status (never "low on hours", no automated reminders); editing/deleting an announcement updates/removes everyone's in-app notification (unsent emails dropped); edit school results (marks replaced, optional new scan), goals/observations (admin any, staff own), class materials (title, description, link) | Done | Integration `AdminCrudFinalTests` (5); Puppeteer `admin-crud-final.mjs` + re-run of `admin-crud`, `admin-crud-more`, `fees` at 375/768/1440: no overflow, console errors or failed requests. No schema change. |
| Finance + people who left (2026-11-24, owner request): Fees ▸ Finance — income (fee payments), salaries paid, expenses (new `Expense` entity with categories; add/edit/delete, audited) and profit for a month or year (cash basis), 12-month trend, where the money went, one money-in-and-out list; "People who left" on Fees and Finance — archived/inactive students who still owe fees and teachers with salary still owed or paid in advance (earned − paid), kept out of the current lists | Done | Unit `FinanceRulesTests` (8); integration `FinanceTests` (3: expense CRUD/validation/roles/isolation, summary totals and voided payments, former balances incl. advance and settled); Puppeteer `finance.mjs` + `fees.mjs` at 375/768/1440: no overflow, console errors or failed requests. Migration `Expenses` is additive (1 table). |
| Salaries + Finance connected (2026-11-24): fixed the Salaries list being hidden on desktop (also the automations SMS log); "Add salary payment" and per-teacher "Pay" (any amount) through one shared dialog also used on the teacher page and Finance; teacher Salary card moved under "About"; Finance rebuilt — Month/Year/custom dates, previous-period comparison, filterable totals, transactions API (`GET /finance/entries`, search/kind/category/sort/paging + In/Out/Net and per-kind counts) and CSV export, receipt/slip links per line, deep links from Salaries/Reports, Finance on the dashboard shortcuts; shared `FinanceLabels` and `CsvText` | Done | Unit `FinanceRulesTests` (13 incl. previous period); integration `FinanceTests` (5: + search/filter/sort/paging/CSV, salary payment visible on teacher/Salaries/Finance with idempotent retry); Puppeteer `salaries.mjs`, `finance.mjs`, re-run `fees.mjs`, `admin-crud.mjs` at 375/768/1440. No schema change. |
| Marketing module + marketing team portal (2026-11-24, owner request): new sign-in role `Marketing` with only `marketing.manage`; leads (enquiries) with search/filters/sort/paging/CSV, duplicate-phone guard, one-tap status, follow-up day; contact log (calls, WhatsApp, email, visits, notes) that moves the lead and sets the next follow-up; campaigns (channel, where, dates, budget, spent) with leads, admissions, cost per lead/admission and conversion; overview (leads, calls, answer rate, admissions, conversion, spend, follow-ups due/overdue, pipeline, sources, campaigns, team, day by day, change from the period before); admin-only team accounts (create with one-time password, switch off, reset, delete) and admin-only link from a lead to the admitted student | Done | Unit `MarketingRulesTests` (14); integration `MarketingTests` (3: the marketing role is refused or gets nothing on 40 student/teacher/fee/finance/class endpoints, other roles and another institution are shut out, full lead lifecycle with figures, campaign rules, team accounts); Puppeteer `marketing.mjs` as a real marketing user and as admin at 375/768/1440. Migration `Marketing` is additive (3 tables). Not built: automatic lead capture from Meta/Google/website forms, click-to-call or call recording, WhatsApp sending. |
| Marketing additions + small fixes (2026-11-24, owner request "do the other things"): public website enquiry form (admin switch, honeypot, daily cap, rate limit, duplicate-safe, counts-only notification) and spreadsheet import of leads; targets per team member shown against actuals; morning follow-up reminders (one per person per day); trial class day/time/notes on a lead with "coming up" list; campaign spend recorded as Marketing expenses so it counts in Finance once; "referred by" with a top-referrers list; student status **On hold** (keeps sign-in and stays on fee lists, cannot be booked); failed sign-in attempts no longer rewrite the whole account row (the photo race); tables no longer cause sideways page scroll from hidden labels | Done | Unit `MarketingRulesTests` (15); integration `MarketingTests` (6 incl. public form closed/open/spam/duplicate, import, trials, referrers, targets, reminder once per day, on-hold rules, lockout); Puppeteer `marketing.mjs` incl. the public form in a signed-out browser. Migration `Marketing` (regenerated before first deploy): 4 new tables, 2 new columns. Not built: direct Meta/Google lead sync and WhatsApp messages to parents — both need the owner's provider accounts; trial classes are not on the class calendar (a lead is not a student). |
| Phone polish + WhatsApp channel (2026-11-24, owner request): shared `Choice` component — single-choice pill groups become dropdown lists below 768 px (paid by, expense category, lead source, campaign channel, contact kind/outcome, lead status); page actions, filters and dialog actions aligned on phones; toasts no longer block taps; automated parent messages can go by WhatsApp through Twilio when the sender is `whatsapp:+…` | Done | Puppeteer `mobile-dropdowns.mjs` at 375 px (adds an expense and a lead through the dropdowns, 10 phone screens without overflow, pills still on desktop). WhatsApp sending not exercised against a real Twilio WhatsApp sender. Not built: direct Meta/Google lead sync (needs the owner's ad accounts and an approved Meta app). |
| Responsive audit + optimisation pass (2026-11-24, owner request): layout audit of 64 screens (admin, teacher, student) at 360, 768, 1024 and 1280 px — no horizontal overflow, nothing off-screen, no console or request errors; three tap targets raised to 44 px; a results table given its scroll wrapper; long tag labels ellipsised. Code: `CentreService` (currency, time zone, today — replaces private copies in five services and caches per request); Reports no longer asks for each teacher's pay separately; conversation unread counts in one query; cancelling a series clears doubt follow-ups in one update; user-name lookups select two columns instead of whole rows; one open-lead predicate and one duplicate-lead check (reads only same-name leads); shared period validation; `ConfirmDialog` (9 copies removed) and `PeriodSwitcher` + `Periods` (Finance and Marketing) | Done | Unit 230; integration 143 (new `MessagingUnreadTests`); all 8 Puppeteer flows re-run on the optimised build. Reviewed but deliberately left: per-item queries in SMS queueing, the doubt follow-up job, weekly digest and platform lists (jobs or rarely used; change needs their own tests), all-time completed-class reads for salary (needed for "owed to date"; fine at one centre's size), and merging older duplicate CSS rules. |
| Docker images & compose | Done | Images build; full E2E suite passes against the containerised stack — see "Containers" |
| Free demo hosting (2026-11-06; database moved to PostgreSQL on the API VM with Hangfire on and nightly backups, 2026-11-15): `deploy/oracle/` (two Oracle Always Free micro VMs, Caddy HTTPS), `deploy.sh` redeploy script; fix so `Jobs:Mode=Inline` also starts in Development | Done (demo only, fictional data; not production) | Live over HTTPS: health endpoints 200, API docs and port 8080 not public, HTTP redirects. Puppeteer against the live site: admin sign-in forced to change password, a demo student changed password and reached the dashboard at 1440 and 375 px, no console errors or failed requests. `HostStartupTests` fails without the fix and passes with it. Limits listed in DEPLOYMENT.md |
| First-admin set-up (2026-11-06): `create-institution` maintenance command creates the institute (active subscription, no trial) and its first administrator on an empty database; refused once any institution exists; temporary password generated or supplied via `Bootstrap__AdminPassword`, always changed at first sign-in; policy-violating supplied password needs `--allow-weak-temporary-password`; audited as `tenant.bootstrapped` | Done | Integration (`CreateInstitutionTests`, 3 tests on their own empty databases): weak password refused without the flag and nothing created; with the flag one institution + one admin, password not echoed, sign-in forced to change, weak new password rejected, strong accepted, old password dead, repeat run refused; generated-password path; missing/invalid options; refused on a database with institutions. Run for real on the hosted environment after clearing the demo data; browser check at 1440 and 375 px |
| CI (GitHub Actions: build, format, unit, integration, E2E; Flutter job commented out) | Written | Not run on GitHub (no remote configured) |
| Documentation | Done | README, ARCHITECTURE, DESIGN, DEVELOPMENT, DEPLOYMENT, user guide |

## Test results (latest local run)

* 2026-11-24 (optimisation pass): unit **230 passed**; integration **143 passed, 0 failed**; `dotnet format` clean.
* 2026-11-24 (marketing additions): unit **230 passed**; integration **142 passed, 0 failed**; `dotnet format` clean.
* 2026-11-24 (salaries + finance connected): unit **215 passed**; integration **135 passed, 1 failed** (the same `ProfilePhotoTests` race, passes alone). `dotnet format` clean.
* 2026-11-24 (finance): unit **210 passed**; integration **133 passed, 1 failed** — `ProfilePhotoTests.Student_photo_is_only_visible_to_the_student_admins_and_their_teachers`, which passes alone (6/6). Likely cause (pre-existing): sign-in saves the whole account row (`UserManager.UpdateAsync`), so a sign-in racing a photo change can drop the new photo; other tests sign in as the same student in parallel. `dotnet format` clean.
* 2026-11-24 (remaining admin gaps): unit **202 passed, 0 failed**; integration **131 passed, 0 failed**; `dotnet format` clean.
* 2026-11-24 (all admin CRUD): unit **202 passed, 0 failed**; integration **126 passed, 0 failed** after updating `MySubjectsTests.Classes_without_a_chapter_are_grouped_under_other_classes` to book a one-to-one class (one-to-one-only rule). `dotnet format` clean.
* 2026-11-23 (admin delete + fee plans): unit **202 passed, 0 failed**; integration **118 passed, 2 failed** — `MySubjectsTests.Classes_without_a_chapter_are_grouped_under_other_classes` (books a group class, refused by the one-to-one-only rule of 2026-11-12; pre-existing) and `ProfilePhotoTests.Student_photo_is_only_visible_to_the_student_admins_and_their_teachers` (passed when re-run alone; flaky under parallel load). `dotnet format` clean.
* 2026-11-15 (PostgreSQL move): unit **138 passed, 0 failed**; integration **80 passed, 1 failed** against PostgreSQL 18 (Testcontainers). The failure, `MySubjectsTests.Classes_without_a_chapter_are_grouped_under_other_classes`, also fails on SQL Server: it schedules a group class, which the one-to-one-only rule (2026-11-12) now refuses. Two tests that depended on run order (`DiagnosticTests.Demo_diagnostic…`, `MySubjectsTests.Teachers_see_only…`) were made order-independent. `dotnet format` reports 12 pre-existing whitespace issues in `Fees/FeeService.cs` (not touched here).
* Earlier: Unit tests **53 passed** and integration tests **29 passed** against SQL Server 2022.
* Playwright E2E (re-run 2026-11-01 after the single-institute changes): **43 passed, 0 failed** (desktop journeys, mobile overflow, axe on 8 pages, visual regression for sign-in/offline at desktop and mobile)
* `dotnet format --verify-no-changes --severity error` (as in CI): clean
* Issues found by these runs and fixed: session times rendered in UTC in lists (component parameter bug), ARIA `pressed/selected` states rendered empty, secondary-text contrast below AA, mobile top bar overflow, missing access-denied page, query-string binding failing for optional filters, admin activity feed showing sign-ins.

## Mobile (Flutter, `mobile/student_sync`) — PARKED

> **Owner decision 2026-11-04:** the Flutter app is out of scope for this phase. Only the web portals and the installable PWA are delivered. The code stays in the repository unchanged, its CI job is commented out, and the project skills no longer ask for Flutter parity. The notes below record the state at the time it was parked.

* **Built:** sign-in (institution code, temporary-password change, session-expiry handling), role-based navigation.
  * **Student:** home with Join, classes and class detail (notes, materials, recordings list, own attendance), assignments (draft and submit text), exams (all 8 question types, autosave, server-deadline countdown, result), doubts (ask, reply, confirm or reopen), profile and notifications.
  * **Teacher:** dashboard, classes with attendance for one or many students, class preparation, students, doubts, grading.
  * **Parent:** child switcher, calendar, progress.
  * Admin and super-admin accounts are directed to the web portal.
* **Engineering:** single in-flight token refresh with rotation safety, secure storage, Android backups disabled, one status mapping, IANA time zones, idempotency keys, and loading/empty/error/forbidden states on every screen.
* **Verified:**
  * `flutter analyze` clean; `flutter test` **65 passed** (2026-11-02).
  * `flutter build ios --simulator --debug` and `flutter build apk --debug` passed. The video player added later has been compiled for iOS but not yet for Android.
  * **Device walkthrough against the live API on an iPhone 17 Pro simulator: passed (re-run 2026-11-02).** It covers registration form, a batch student (month calendar, class Videos tab, playing an unlocked video, a locked video under Learning), a one-to-one student, a teacher (dashboard, pre-recorded videos with Access controls, class preparation, attendance editor, students, grading, doubt reply), a parent being refused sign-in, and the admin "use the web portal" screen. Screenshots are in `mobile/student_sync/docs/screenshots/`; `27_`–`30_parent_*` are from the earlier run, before parents were switched off.
  * Re-run with `DEMO_PASSWORD=… mobile/student_sync/scripts/capture_screenshots.sh <simulator-udid>`.
* **Not verified:** recording playback against a real media file; the demo data has no recording media.
* **Not in the mobile app:** push delivery (no FCM/APNs credentials), file uploads (camera, gallery, voice), messaging and announcements, teacher authoring and AI review (web only), offline caching, deep links, Arabic RTL, dark mode, release signing and icons.

## Containers

* `docker compose --profile app build` succeeds: `studentsync-api` 519 MB and `studentsync-web` 378 MB, both multi-stage, non-root, port 8080.
* With the stack running in containers (API with Hangfire, Web, SQL Server 2022 at the time, Mailpit):
  * both health endpoints reported healthy;
  * the full Playwright suite passed against the containers (**31/31**), with no API errors logged;
  * scheduling a lesson for a non-demo student produced a real email through Hangfire and SMTP, captured by Mailpit, with the delivery recorded as `Accepted`. Demo accounts are deliberately never emailed and show as `Skipped`.

## Not implemented / limitations (honest list)

* **External providers not configured:** Claude API key (AI drafts and assistant inactive), automatic transcription provider (teachers upload transcripts), push notifications (built 2026-12-29 as Web Push for the web app and installed PWA on Android, iOS and desktop; needs the server key pair `Push__Vapid__*`, see DEPLOYMENT.md; the parked Flutter app has no sender), Google Meet/Calendar OAuth (manual meeting links and ICS export instead), payment/billing provider (subscriptions managed manually).
* **Teacher subjects connect everything (2026-11-13):** a teacher creates classes, questions, exams and assignments only
  in the subjects on their profile (`AccessPolicy.EnsureTeachesSubjectAsync`, 400 with a plain reason; admins unlimited);
  subject pickers call `GET /academics/subjects?mine=true`. `TeacherSubjectsTests` covers it. The teacher's Students menu
  opens the admin's Students table (`/teacher/students`, API-scoped, no Edit/Admit); the old phone-style list was removed.
* **Fees (prepaid hours), first slice (2026-11-13):** admin sells hour packages (hours, price, start, pay-by, optional
  first payment), records payments (amount ≤ due, not in the future), voids mistaken payments (kept with reason) and
  cancels unpaid packages; `GET /students/{id}/fees`, `POST /students/{id}/packages[/{pid}/payments|/{pid}/cancel]`,
  `POST /students/{id}/payments/{pid}/void`, `GET /fees/due`; migration `HourPackagesAndFees`. Hours used are counted
  from attendance (present/late, class not cancelled, exact minutes, from the first active package's start) — so a
  class is never charged twice. Not yet: a stored hour ledger with manual hour adjustments, institute billing policy
  settings (absence/late charging, rounding), package catalogue/price list, expiry, teacher/student views of hours,
  low-hours notifications and an "On hold" student status.
* **Exceptional super-admin support access** (time-limited, audited access to institution content) is not implemented; super admins have no access to learning content at all.
* **Role permissions** are a fixed matrix shown read-only; per-institution permission customisation is not implemented.
* **Recurring series** are materialised up-front (≤400 sessions / 3 years); there is no "edit all future occurrences" — reschedule individually or cancel the rest of the series and create a new one.
* **Recording player:** HTML5 player with resume; no chapters/bookmarks/speed UI beyond the browser's native controls; no thumbnails.
* **Translations:** shell and navigation only for Arabic/Malayalam; content pages are English.
* **Competitor research matrix** (spec §37) and user-journey diagrams beyond those in ARCHITECTURE.md were not produced.
* **Visual regression:** pixel baselines exist only for the static sign-in and offline pages (desktop + mobile, macOS-rendered; skipped in Linux CI). Data-driven screens were reviewed through manual screenshot inspection.
* **Backup/restore drill** and load testing not performed.
* **Web session store** is in-memory (single web node); configure a distributed cache for multiple nodes.
* **Malware scanning** of uploads is not implemented (type, size and signature checks only).

## Resume instructions

1. `docker compose up -d postgres mailpit`
2. `dotnet run --project src/StudentSync.Api -- seed-demo`, then run API and Web (see DEVELOPMENT.md).
3. Re-run the three test suites before and after changes.
4. Next increments, in priority order: S3/Azure Blob `IFileStorage`, Google Meet/Calendar OAuth, fees module, full content localisation, visual regression baselines.

## Daily experience and one-to-one scheduling — 2026-11-12

Implemented in source: role-specific daily action cards on admin/teacher/student home,
illustrated admin/planner heroes, responsive layouts and reduced-motion-safe transitions.
The student-first class planner supports one selected student, teacher, subject, weekly
weekday selection, duration, end date or occurrence count, and date/conflict preview.
Optional chapter/goals and advanced recurrence controls are collapsed. Saving requires
a preview matching the current request; conflict acknowledgements do not invalidate it.
The API rejects new non-one-to-one schedules and requests without exactly one student.
Historical class records are retained. Group/batch entry points were removed from active
navigation; legacy catalogue routes/data remain for compatibility.

Regression coverage added/updated in `ApiTests.cs`, plus a read-only Puppeteer journey
in `tests/e2e/puppeteer/daily-class-planner.mjs` for all three roles at 375/768/1440px.
`node --check` and `git diff --check` pass. Build/test execution is **not verified**:
.NET build/test projects have no restored `project.assets.json`; npm installation fails
with registry DNS `ENOTFOUND`; Docker socket access is denied. No screenshots or axe
results are claimed for these changes. Other detailed modules (exams, assignment entry,
content management, reports) retain their existing implementations and still need an
end-to-end usability review before describing the entire UI redesign as complete.

Local follow-through: improved student-directory identity rows and account-creation
help, corrected daily/interval schedule summaries, kept action focus order aligned
with visual order, and guarded saving against unacknowledged or empty previews.
Added integration coverage for an admin previewing and creating six Monday/Thursday
classes for one student with the same teacher and local time. Extended the browser
journey to verify editing duration invalidates a preview. These tests remain unrun:
`dotnet build --no-restore` reports NETSDK1004; `npm ci --offline --ignore-scripts`
reports ENOTCACHED; the Puppeteer command reports ERR_MODULE_NOT_FOUND. JavaScript
syntax and whitespace checks pass. Changes are local; no Oracle deployment was made.

Usability review follow-up: replaced the long planner with three guided steps and
preserved inputs across Back/Next; added step validation, keyboard heading focus,
busy-state form disabling and reduced dashboard decoration for active institutes.
Puppeteer checks now cover step validation, input retention, stale previews and all
three steps at each viewport. `node --check` and `git diff --check` pass. Local :5090
is not running, `project.assets.json` is absent, and DNS resolution for api.nuget.org
and registry.npmjs.org fails in this environment. No live UI, screenshot, accessibility,
compiled build or end-to-end success is claimed for this follow-up.

## Admin home with charts (2026-11-24)

The admin dashboard (`/admin`) now shows six numbers (students, teachers, classes in the next 7 days, income and profit
or loss this month, fees due) and four charts: money in and out for the last six months, attendance for the last 30
days, active students by class, and this month's enquiries. Coming up, Needs you and Fees due stay below; the recent
activity card was removed. New shared components `DonutChart` and `MonthBars` (plain SVG, design tokens). No new API or
schema: the page reads `finance/summary`, `reports/students` and `marketing/overview`.

Verified locally on demo data: build 0 errors; unit 230/230; integration 143/143 on the second run (the first run had
one failure, `LearningProfileTests.Admin_manages_curricula…`, with a sign-in lockout "Too many failed attempts" — it
passed on rerun and is not in code this change touches, but it is a flaky test worth fixing); whitespace and style
format checks clean; Puppeteer `admin-dashboard.mjs` (new, read-only) and `fees.mjs` pass at 375/768/1440 with no
overflow, console errors or failed requests; screenshots inspected at all three sizes. Not run: the other Puppeteer
flows, the 64-screen layout audit and an axe pass after this change. Not committed and not deployed.

### Dashboard layout pass (2026-11-24, later the same day)

Reworked for a cleaner, fully responsive overview: six number tiles (income and profit compared with last month, fees
due with its overdue count), and one card grid driven by container queries (1, 6 or 12 columns by the real content
width). The money card now leads with this month's received / paid out / profit; `MonthBars` is built from plain
elements and stretches to the card; `DonutChart` gained `Compact`. Design notes: DESIGN.md "Admin home with charts".

Verified locally on demo data: build 0 errors; unit 230/230; integration 143/143; whitespace and style format clean;
Puppeteer `admin-dashboard.mjs` at 360/375/768/1024/1280/1440 (no page overflow, nothing spilling out of a tile or
card, no console errors or failed requests; screenshots inspected), `fees.mjs` (selector updated to the tiles), and
the 64-screen layout audit at 360/768/1024 all pass. `daily-class-planner.mjs` had a stale count of dashboard numbers;
its selector was updated but the script was not re-run. Not run: the remaining Puppeteer flows, the Playwright pixel
baselines and an axe pass. Two earlier failed `fees.mjs` runs left a demo student owing extra in the local database only.

## Edit and delete for every recorded payment (2026-11-24, owner decision)

Owner decision: the admin can correct or delete every entry, including money. This replaces the earlier rule that a
payment is never edited. New: `PUT /teachers/{id}/pay/payments/{paymentId}` and `PUT /students/{id}/payments/{paymentId}`
(admin only; same validation as recording; a fee payment can never push a package over its price; a removed payment
and a gateway-confirmed online payment cannot be edited; the audit entry keeps the figures before → after). "Delete"
is still the existing remove-with-a-reason: the entry leaves every total and stays on record as removed.

Web: one shared `PaymentEditor` (edit salary payment, edit fee payment, delete with reason) used on Finance (every
income and salary line now has edit and delete, as expenses already had), Fees ▸ Salaries (new "Payments in <month>"
list with slip, edit, delete), the teacher's Salary card and the student's Fees card. `SalaryPaymentDialog` doubles as
the edit form.

Verified locally: build 0 errors; unit 230/230; integration 144/144 (new
`FinanceTests.Admin_can_correct_fee_and_salary_payments_and_nobody_else_can`: corrections, limits, wrong owner id,
teacher and student refused, audit entries, removed payment not editable); format clean; Puppeteer `salaries.mjs`
(edit in Finance, delete on Salaries), `fees.mjs` (edit a fee payment twice) and `finance.mjs` pass; layout audit clean
at 360 and 1024. Not run: the other Puppeteer flows and an axe pass. Not committed, not deployed.

## Deleted students and teachers are gone from everywhere (2026-11-24, owner decision)

Rule: a deleted person (status `Archived`, shown as "Deleted") is off every working screen and figure and kept in one
place only — Students ▸ Deleted / Teachers ▸ Deleted (admin only) — with their full record, money still open and a
Restore button. Money already received or paid stays in Finance. A full-code audit (every query on students, teachers,
sessions, participants, fees, salaries, assessments, doubts, messages, automations) preceded the change.

What changed, by area:

- **Delete / restore** (`PeopleService`): delete also withdraws pending class-change requests, skips queued SMS and
  frees open doubts of a deleted teacher; the edit form can no longer set Deleted; new `POST /students/{id}/restore`
  and `/teachers/{id}/restore`; only admins may list deleted people.
- **Two choke points**: `NotificationService.NotifyAsync` skips switched-off accounts (and guardians of deleted
  students); `SmsOutbox` neither queues nor sends for a deleted student. `AccessPolicy.StudentsTaughtBy` excludes deleted
  students, so teachers no longer see or count them anywhere.
- **Money**: Fees due and its totals exclude deleted students (`FeeService.StudentScope`); Salaries excludes deleted
  teachers; `finance/former` now means deleted people only and is shown with their records; Fees and Finance show one
  line with a link when something is still open. Finance transactions keep past payments (cash).
- **Classes**: class lists and the calendar hide classes whose only students were deleted (still on that student's
  record); registers and class details leave deleted students out; a class of a deleted teacher or student cannot be
  rescheduled. Teacher hours and pay are unchanged by deleting a student.
- **Dashboards, reports, hours**: attendance and doubt alerts, to-grade lists, teacher report rows, batch counts and
  "their students" exclude deleted people.
- **Learning**: doubts lists and routing, assignment recipients / submissions / counts, exam results, progress reports,
  subject and course teacher/student lists and counts, "my teachers" and "my subjects".
- **Messages and automations**: conversations with only deleted people, batch announcements, attendance nudges,
  morning and month summaries, weekly parent digest.
- **Web**: "Deleted" filter and note on Students and Teachers (with `FormerBalances`), Restore on rows and on the record
  banner, no "Add classes" for a deleted student, reworded delete dialog.
- Also: Finance transactions on the same day now list the newest entry first.

Verified locally: build 0 errors; unit 230/230; integration 145/145 (new `DeletedPeopleTests`; two older tests updated
to the new rule); format clean; Puppeteer `admin-crud`, `admin-crud-final`, `finance`, `salaries`, `fees`,
`admin-dashboard`, `marketing`, `teacher-profile` pass; 64-screen layout audit clean at 360 and 1024.

Follow-up the same day (owner: "sort out these issues also"), closing the limits first listed here:

- **Head-count**: class lists, class details and the attendance register count and list current students only (a
  class left with only deleted students keeps its count: it is their record).
- **Reports**: assignment totals for a period (expected, submitted, graded, late) and students-per-subject leave out
  deleted students.
- **Deleted teacher's name**: on a current student's past classes, assignments and hours the teacher shows as
  "Former teacher" without a photo (`DeletedPeople.TeacherName`); the name returns on restore.
- **Payment links**: deleting a student closes their open links at the gateway (or cancels them locally when no
  gateway is connected); no new link can be made for a deleted student.
- **Tests**: `DeletedPeopleTests.Learning_records_of_deleted_people_vanish_and_come_back_on_restore` (sign-in refused,
  doubts, assignment counts / recipients / submissions, conversations, teacher's students, "my teachers", teacher name
  on classes and hours, no notification from a notice sent meanwhile, and all of it back after restore including
  sign-in); the first test now also has a two-student class (head-count, student list, register);
  `AutomationTests.Deleting_a_student_closes_their_open_payment_link_and_no_new_link_can_be_made`.
- **Intermittent test fixed**: `LearningProfileTests.Admin_manages_curricula…` picked "the first academic year", which
  could be a spare year another test creates and deletes in parallel; it now uses the centre's current year.
- **Older browser flows repaired** (script faults, not app faults): `daily-class-planner` (six admin shortcuts),
  `academics-edit` (waits for the dialog), `diagnostic` / `learning-profile` / `ui-refresh-detail` (click the on-screen
  copy of a link, not the hidden phone/desktop twin; the right Class 10 Mathematics), `install-banner` (short wording
  on phones).

Verified locally after the follow-up: build 0 errors; unit 230/230; integration 147/147 in four consecutive runs;
format clean; all 29 Puppeteer flows pass; 64-screen layout audit clean at 360, 768, 1024 and 1280.

Still open (reviewed, left): a lead keeps its link to a deleted student's record (admin only; it opens the Deleted
record); Finance transactions keep the names of deleted people on past payments (cash ledger, admin only); exam
results of deleted students are hidden from result lists but an exam's question statistics were not reviewed. Not
committed, not deployed.


### Cancel or change one class; put a cancelled class back (owner request 2026-12-27)

The owner cancelled one date and the whole weekly plan went (a tick box that was easy to miss, and stayed ticked on the
class page). Now:

- **One class is the rule.** Cancel and Change start at "Only this class" every time. A wider choice is offered only
  when the plan has later classes, names how many, and lists the dates it touches before anything happens
  (`GET sessions/{id}/plan`); the button says the number ("Cancel 3 classes", "Change 2 classes").
- **Cancel scopes:** this class; this and the later classes of the same weekday (`SameWeekdayOnly`, new); this and all
  later classes of the plan. One shared dialog (`ClassCancelDialog`) on Add classes, the student's page and the class page.
- **Put back** (`POST sessions/{id}/restore`, `ClassRestoreDialog`): a cancelled class that has not started goes back
  as it was, alone or with the classes cancelled in the same action. It is a new booking: teacher active and free
  (always refused when busy), student active and free (or confirmed), hours must cover it; all or none. History keeps
  both steps (`ScheduleChangeType.Restored`), audited `session.restored`, teacher and student are told. Admins put back
  any class; a teacher only their own class that they cancelled themselves.
- **Where:** "Undo" straight after a cancellation; "Cancelled classes (n)" under the student's booked classes
  (`GET sessions/cancelled?studentId=`); "Put class back" on a cancelled class's page.
- Tests: `CancelRestoreTests` (7), `add-classes-flow.mjs` (scope, dates, undo, cancelled list, phone dialog, the
  class page's "Put class back", axe).

**Review pass (independent reviewer; authorization, tenancy, hours and clash checks found sound).** Fixed: a class
cancelled again after being put back now tells the teacher and student again (the notification key carries the moment);
the Undo strip is dropped when another student is picked or anything else changes, so it never puts back stale
classes; "cancelled together" is exact (`LearningSession.CancelGroupId`, migration `AddSessionCancelGroup`, one
nullable column; older rows fall back to plan + note + kind + moment) and is counted over the whole plan, so the number
shown is what is put back; a 500-character note no longer blocks a put-back; a put-back also refuses a class with no
student, a retired subject, and a teacher who no longer teaches the subject; the class page asks the server
(`GET sessions/{id}/restore`) and shows "Put class back" only where it will work, with the classes cancelled with it.
Left as is: `SessionSeries.IsActive` is written but read nowhere; doubts unlinked by a cancellation are picked up by
the normal carry-forward, not re-linked; notification times use the class's time zone, as cancellations already do.

## Parent portal and the competitor-comparison features (2026-12-29, owner decision)

The owner reversed "parents cannot sign in" and asked for the features listed in the teaching comparison.

| Feature | Status | Checked by |
|---|---|---|
| Parent sign-in: admin-created (admission, student page, People ▸ Parents), one-time password, switch off / reset / delete, several children | Done | `FamilyTests`, `family.mjs` |
| Parent home (`/parent`): next classes, class reports with homework, chapters, monthly reports, hours and fees, attendance, exam results; read-only, own verified child only, no Join link | Done | `FamilyTests`, `family.mjs` (375/768/1440, axe) |
| A parent reaches nothing else: `ParentGate` (API allow-list) and `AppPage` (web pages) | Done | `FamilyTests`, `family.mjs` |
| Weekly summary of the child's week to parents (notification; SMS to the guardian's phone when switched on in Automations) | Done | `FamilyTests` (wording), job not run against a clock in a browser |
| Teacher rating (monthly, 1 to 5, admins only read it) by parents and students; admin view with averages | Done | `FamilyTests`, `family.mjs` |
| Requests to the centre: meeting with a teacher (parents), another teacher (parents and students); admin answers at `/admin/family` | Done | `FamilyTests`, `family.mjs` |
| Named mentor per student | Done | `FamilyTests`, `family.mjs` |
| Chapter and quick-check score on the class report; chapter-wise progress for student, parent, teacher and admin | Done | `FamilyTests`, `family.mjs` |
| "Best time to call" on the enquiry form and the website callback form; shown on the lead | Done | `family.mjs` (form), build |

Design choices to confirm with the owner: parents do not message teachers, do not get the class link, and do not give
consent or change anything; parent accounts that existed before this change are switched off by the migration until the
admin switches them on. Not built, by decision: whiteboard / in-app video, native app, WhatsApp reminders. Left as is:
the team cannot edit a lead's "best time to call" after it arrives; older parent branches in a few services are
unreachable behind `ParentGate` and were not removed.

## Notifications asked by the device itself; pictures and videos on class notes (2026-12-30, owner request)

Why: on the live site 1 of 8 people had a device registered (sending itself worked: every push sent was accepted), and
"Turn on notifications" could end with nothing on screen when the browser answered "no", closed the question or tucked
it beside the address.

| Item | Status | Verified by |
|---|---|---|
| The device's own question on the first tap in the app, and on "Turn on"; not repeated for a week once closed | Done | `push-notifications.mjs` |
| No silent result: question open (where to look), closed, blocked (how to allow), iPhone not on the Home Screen, browser that cannot | Done | `push-notifications.mjs` (open, closed, blocked); iPhone and in-app browser wording by reading only |
| The service worker is registered if missing and never waited for without end | Done | build, `push-notifications.mjs` (round trip) |
| Class notes take up to 10 pictures, videos or PDFs (200 MB each); a note may be files only | Done | `NoteFilesTests`, `note-files.mjs` |
| Files follow the note: staff of the class always, students once published to participants; nobody else; removed or deleted, the link stops | Done | `NoteFilesTests` |
| Student class page shows pictures, plays videos in the page, opens PDFs | Done | `note-files.mjs` (phone width) |

Limits: nothing was tried on a real phone (Android Chrome, iPhone Home Screen app). A video is stored and played as it
was uploaded (no conversion), so a clip in a format the viewer's browser cannot play will not play. Notes saved for
offline keep their text only. The student Library lists notes by title and links to the class for the files.

### Second pass (2026-12-30, later the same day)

| Item | Status | Verified by |
|---|---|---|
| People ▸ Notifications on devices: who is reached, who is not and why, what to tell them (admin only, no device address) | Done | `DeviceReachTests`, `device-reach.mjs` |
| Large JPEG/WebP photos are redrawn at most 2400 px before upload (note files) | Done | `note-files.mjs` (8.7 MB became 2.5 MB) |
| A pasted picture is attached to the note being written | Done | `note-files.mjs` |
| Previews of chosen pictures in the note form; file count in the student Library | Done | `note-files.mjs` (previews); Library count by build only |
| Files of a note that was never saved are retired after three days; bytes of retired note files removed after a week | Done | `NoteFilesTests` |
| Fixed: the video and file icons in the note form's file list were drawn full width | Done | screenshot |

Not done: HEIC photos are not converted (iPhones hand over JPEG when a page asks for pictures); PNG pictures are sent as
they are; nothing was tried on a real phone.

### After an independent review (2026-12-30)

No way was found for anyone to open a note file or the reach list they should not. Fixed from the review: text pasted
from a document is pasted as text (it used to upload a picture of itself); note pictures are loaded at once and opened
at full size through a fresh link (links last five minutes); saving an older copy of a note no longer takes off files
somebody else added (409); JPEG and PNG note pictures lose their metadata on the server (25 MB a picture); the strip
stays to say "Notifications are on" after Allow; "blocked" instructions fit an installed app; only JPEG photos are
redrawn; a failed step in an upload never leaves it "Uploading…"; unsaved files are kept three days, not one.
Left as is: a video paused for more than 30 minutes needs the page reloaded; location inside a video file is not
removed; a 48-megapixel photo is decoded at full size in the browser before it is made smaller; the reach list stops
at 2000 people; the strips for blocked or unsupported devices come back 14 days after "Not now".
