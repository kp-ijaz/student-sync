---
name: teacher-allocation-scheduling
description: Use for student→teacher requests and admin per-subject teacher assignment (with history), teacher availability, timetables, session scheduling in all teaching modes, time zones, recurrence, conflicts and rescheduling.
---

# Teacher allocation and scheduling

> **Flutter is parked this phase (owner decision 2026-11-04).** Student Sync currently ships
> the web portals and the installable PWA only. Treat every Flutter/mobile-app instruction in
> this skill as suspended: do not build, test, mirror or verify anything under
> `mobile/student_sync` until the owner re-enables the app.

## Purpose and triggers

Covers master prompt §7–§8 and CLAUDE.md addendum D–E: a student may request a teacher they
know; an admin assigns teachers per subject; sessions are then scheduled against teacher and
student availability. Use for any change to assignments, availability, timetable views, session
creation/reschedule/cancel, participants, or conflict detection.

## Inspect first

- `src/StudentSync.Domain/Academics/Academics.cs` (`TeacherSubject`, `TeachingArrangement`,
  `TeachingArrangementStudent`, `Batch`), `Domain/Scheduling/Sessions.cs` (`SessionType`,
  `LearningSession`, `SessionSeries`, `SessionParticipant`, `SessionScheduleChange`,
  `TeacherAvailability`), `Scheduling/Recurrence.cs`, `Scheduling/ZonedTime.cs`.
- `src/StudentSync.Application/Scheduling/SchedulingService.cs` (`CheckAsync` conflicts,
  `CreateAsync`, `RescheduleAsync`, `CancelAsync`, `AddParticipantAsync`, `AvailabilityAsync`,
  `ExportIcsAsync`), `Common/AccessPolicy.cs` (`StudentsTaughtBy`, `VisibleSessionsAsync`).
- Endpoints `/sessions`, `/teachers`, `/academics` in `src/StudentSync.Api/Endpoints/LearningEndpoints.cs`
  and `CoreEndpoints.cs`.
- Web: `Components/Pages/Learning/NewSession.razor`, `Sessions.razor`, `Admin/Arrangements.razor`,
  `Teacher/Availability.razor`, `Teacher/TeacherDashboard.razor`, `Student/Timetable.razor`,
  `Shared/MonthGrid.razor`, `Shared/TimeZoneSelect.razor`. Flutter: `features/sessions/`, `features/teacher/`.
- Tests: `tests/StudentSync.UnitTests/DomainTests.cs` (DST, recurrence), `IntegrationTests/ApiTests.cs`
  (1:1 without batch, double-booking blocked, DST series).

## What exists / what is missing

Exists (verified by tests): all four teaching modes, nullable `BatchId`, explicit participants,
recurrence materialised up-front (≤400 occurrences), DST-safe conversion, holidays, teacher
double-booking check, reschedule/cancel with `SessionScheduleChange` history, weekly
`TeacherAvailability`, ICS export, hourly timetable views on web and Flutter.
Missing: a student-teacher-**subject** assignment with status (Requested / Approved / Active /
Ended), effective dates, who approved, and history; a student "preferred teacher" request flow;
teacher capacity; student-availability conflict check. (Teacher substitution with history exists since 2026-12-26.)

## Add classes screen (owner request 2026-12-26)

- As soon as the student is picked, `NewSession.razor` shows their hours (`GET /sessions/student-hours/{id}`: "Add hours for …
  first" blocks the plan; otherwise "N h free to book"), unpaid fees (admin only, a warning, not a block) and the classes
  already booked (`Shared/StudentClasses.razor`, also on the student's page) with Change (date, time, length) and Cancel.
- Times are typed in the signed-in person's own time zone. There is no time-zone switch and no "Times are in …" line; when
  the student or teacher lives elsewhere the screen says what they will see ("Priya sees 9:00 AM India time"). Every other
  screen already shows times in the viewer's own zone.
- "Different each day" gives each weekday its own subject, teacher and start time. A subject with exactly one teacher fills
  the teacher in. Cancel and Create are the last row of the page (on phones Create is in the floating bar).
- "Different each day" also gives each weekday its own length. The booked list starts with the weekly pattern
  ("Fri 3:10 AM · Physics · Daniel · 2 classes").
- Change dialog (`StudentClasses.razor` → `POST /sessions/{id}/reschedule`, `SchedulingService.ChangeAsync`): date, start,
  length, and for admins the teacher (`TeacherId`; history `ScheduleChangeType.TeacherChanged`, both teachers notified).
  `ApplyToLaterInSeries` gives the same change to the later classes of the weekly plan on that weekday; clashes and hours
  are checked for all of them first, then all change or none. A teacher cannot hand a class to someone else (403).
  A weekly plan can therefore hold classes of different teachers: anything that walks a series (change, cancel) must
  filter with `AccessPolicy.CanManageSession` and work out the teacher per class, never from the first class.
- Browser check: `tests/e2e/puppeteer/add-classes-flow.mjs` (includes an axe scan of the screen and both dialogs); API:
  `HoursRuleTests.The_hours_are_known_before_any_class_is_planned`, `ChangeClassTests`.
- A time that became free: after a class is cancelled or moved (student's page, Add classes, the class page, an accepted
  student request) `Shared/FreeSlotDialog.razor` offers the teacher's other classes of that day for it ("Move to 3:00 PM").
  What is offered comes from `GET /sessions/free-time` (`SchedulingService.FreeTimeAsync`: fits, student busy, later
  classes of the weekly plan; admins any teacher, teachers their own day; not on approved leave). The move is
  `POST /sessions/{id}/move-to` (`MoveToAsync`: UTC start, same length and teacher, later weeks of the same teacher only).
  Any new place that cancels or moves a class should call `OfferAsync(teacherId, teacherName, oldStartUtc, oldEndUtc,
  everyWeek)`, except when the class was cancelled as Teacher absent or Holiday. Tests: `FreeTimeTests`,
  `tests/e2e/puppeteer/free-slot.mjs`.
- The Change dialog also changes the subject (`RescheduleSessionRequest.SubjectId` → `LearningSession.ChangeSubject`,
  history `SubjectChanged`): admins any subject in use, teachers only their own; a subject with one teacher fills it in.
- A class keeps the time zone it was booked in: `ChangeAsync` never writes the caller's zone onto the class (callers
  send their own zone only to say what the typed time means). Accepting a student's request needs a new time.

## Rules that must hold (addendum D–E)

- No single mandatory `TeacherId` on `Student`. Model `StudentTeacherAssignment`
  (StudentId, TeacherId, SubjectId, Status, RequestedByUserId, ApprovedByUserId, EffectiveFrom,
  EffectiveTo, Reason). A request is not an assignment until approved by `UsersManage`/`AcademicsManage`.
- Different subjects may have different teachers; only one *active* assignment per (student, subject).
- `AccessPolicy.StudentsTaughtBy` must include active assignments so the teacher sees the student
  before the first session is scheduled.
- Sessions keep today's invariants: batch optional, participants explicit, UTC + `TimeZoneId`,
  recurrence time-zone aware, conflicts explained before saving, history preserved on reschedule.
- Scheduling a one-to-one or private-group session should default the teacher from the active
  assignment for that subject and warn (not block) when the teacher differs.
- Teacher substitution records a `SessionScheduleChange` (add `TeacherChanged` to `ScheduleChangeType`).

## Workflow

1. Entity + `ModelConfiguration.cs` (filtered unique index on active (StudentId, SubjectId); FKs
   `Restrict`), migration reviewed.
2. `TeacherAssignmentService`: request (student, `/me/teacher-requests`), approve/assign/end (admin),
   list by student/teacher, history. Audit each transition.
3. Extend `AccessPolicy.StudentsTaughtBy` with active assignments; add integration test.
4. Scheduling: default teacher from assignment; optional student-availability check (new
   `StudentAvailability` only if the owner wants it — otherwise conflict check against the student's
   existing sessions, which already exists).
5. UI: admin "Teachers" panel on `StudentProfile.razor` (assign per subject, approve requests),
   student "My teachers" with request action, teacher "My students" grouped by subject; timetable
   views unchanged unless the task says otherwise.
6. Notifications: request received (admin), request approved/changed (student, teacher).
7. Seed: assignments for demo students matching existing arrangements.

## Security and permissions

- Students: request only for themselves and only for subjects in their curriculum
  (`StudentCurriculum.SubjectsOf`). Teachers: read own assignments. Admin: everything, audited.
- Validate teacher, student and subject all belong to the tenant and the teacher has the
  `TeacherSubject` capability (warn or block per owner decision; default warn).

## Required tests

- Unit: assignment state machine; "one active per subject"; default-teacher rule.
- Integration: student requests teacher → admin assigns a different teacher; Maths and Physics get
  different teachers; teacher sees the student via `/teachers/me/students` before any session;
  other teacher → 403/404; other institute → 404; existing scheduling tests still pass.
- Browser (puppeteer): admin assigns teacher per subject; student sees "Your teachers"; teacher sees
  the student; schedule a 1:1 class at 1440 px and 375 px.

## Acceptance / reporting checklist

- [ ] Addendum N: "request a preferred teacher and admin can assign another", "different subjects can
      have different teachers" — tests ran and passed.
- [ ] No regression in scheduling/DST/recurrence suites (state counts).
- [ ] Report with commands, counts, screenshots, unverified items.
