using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Application.Reporting;
using StudentSync.Contracts;
using StudentSync.Domain.Academics;
using StudentSync.Domain.Common;
using StudentSync.Domain.Identity;
using StudentSync.Domain.People;
using StudentSync.Domain.Scheduling;
using StudentSync.Domain.Tenancy;

namespace StudentSync.Application.People;

public sealed class PeopleService(
    IAppDbContext db, ICurrentUser user, ITenantContext tenant, AccessPolicy access, IUserAccountService accounts, IClock clock, AuditService audit, ProgressService progress, PhotoUrls photos,
    SchoolReportService schoolReports, Fees.PaymentLinkService paymentLinks, Microsoft.Extensions.Logging.ILogger<PeopleService> logger)
{
    private async Task<Tenant> TenantAsync(CancellationToken ct) => await db.Tenants.FirstAsync(t => t.Id == tenant.TenantId, ct);

    private async Task EnsureCapacityAsync(UserRole role, CancellationToken ct)
    {
        var sub = await db.Subscriptions.Include(s => s.Plan).FirstOrDefaultAsync(ct);
        if (sub is null || !sub.IsUsable) throw new DomainException("Your institution's subscription is not active.", "subscription_inactive");
        if (role == UserRole.Student && await db.Students.CountAsync(s => s.Status == PersonStatus.Active, ct) >= sub.Plan!.MaxStudents)
            throw new DomainException($"Your plan allows {sub.Plan.MaxStudents} active students. Upgrade to add more.", "plan_limit");
        if (role == UserRole.Teacher && await db.Teachers.CountAsync(s => s.Status == PersonStatus.Active, ct) >= sub.Plan!.MaxTeachers)
            throw new DomainException($"Your plan allows {sub.Plan.MaxTeachers} active teachers. Upgrade to add more.", "plan_limit");
    }

    private static string TimeZoneOr(string? requested, string fallback)
    {
        if (string.IsNullOrWhiteSpace(requested)) return fallback;
        if (!ZonedTime.TryFind(requested, out _)) throw RequestValidationException.For("timeZoneId", "Choose a valid time zone.");
        return requested;
    }

    // ---------------- Teachers ----------------

    public async Task<PagedResult<TeacherDto>> TeachersAsync(PersonQuery q, CancellationToken ct)
    {
        access.Require(Permissions.UsersView);
        var items = db.Teachers.AsQueryable();
        // Deleted teachers are hidden unless an admin asks for them (Teachers ▸ Deleted); nobody else can list them.
        if (q.Status == PersonStatus.Archived && !user.Has(Permissions.UsersManage)) throw new ForbiddenException();
        items = q.Status is { } st ? items.Where(t => t.Status == st) : items.Where(t => t.Status != PersonStatus.Archived);
        var byEmail = user.Has(Permissions.UsersManage); // only the admin finds somebody by their sign-in email
        if (!string.IsNullOrWhiteSpace(q.Search)) items = items.Where(t => t.User!.FullName.ToLower().Contains(q.Search.ToLowerInvariant()) || (byEmail && t.User.Email!.ToLower().Contains(q.Search.ToLowerInvariant())));
        // The admin's notice "N teachers have no class link" opens exactly those teachers.
        if (q.NoClassLink == true) items = items.Where(t => Scheduling.SchedulingService.TeachersWithNoWayToJoin(db, clock.UtcNow).Contains(t.Id));
        var total = await items.CountAsync(ct);
        var page = await ProjectTeachersAsync(items.OrderBy(t => t.User!.FullName).Skip((q.SafePage - 1) * q.SafePageSize).Take(q.SafePageSize), ct);
        return new PagedResult<TeacherDto>(page, q.SafePage, q.SafePageSize, total);
    }

    /// <summary>One teacher: admins (and staff with users.view) see any teacher; a teacher sees only themselves.</summary>
    public async Task<TeacherDto> TeacherAsync(Guid id, CancellationToken ct)
    {
        if (!(access.IsTeacher && id == user.UserId)) access.Require(Permissions.UsersView);
        return (await ProjectTeachersAsync(db.Teachers.Where(t => t.Id == id), ct)).FirstOrDefault() ?? throw new NotFoundException("Teacher");
    }

    private async Task<List<TeacherDto>> ProjectTeachersAsync(IQueryable<Domain.People.Teacher> teachers, CancellationToken ct)
    {
        var rows = await teachers
            .Select(t => new
            {
                Dto = new TeacherDto(t.Id, t.User!.FullName, t.User.Email!, t.EmployeeCode, t.Specialisations, t.Bio, t.Status, t.User.TimeZoneId,
                    db.TeacherSubjects.Where(x => x.TeacherId == t.Id).Select(x => new LookupItem(x.SubjectId, x.Subject!.Name, x.Subject.Course!.Name)).ToList(), null,
                    t.Phone, t.ExperienceYears, t.Languages, t.JoinedOn,
                    t.Qualifications.OrderBy(x => x.SortOrder).Select(x => new TeacherQualificationDto(x.Title, x.Institution, x.Year)).ToList(), t.MeetingUrl),
                t.User.PhotoFileId,
            })
            .ToListAsync(ct);
        // Staff photos may be shown to anyone signed in at the institution; the phone number only to admins.
        var admin = user.Has(Permissions.UsersManage);
        // The class link reaches students only through their own classes (the Join button), never through a teacher list.
        // The sign-in email is a contact detail too: the admin's, and each teacher's own.
        // A colleague is a name, a photo and what they teach: the staff code, joining date and qualifications are the
        // admin's record of that person (and each teacher's own).
        return rows.Select(r => (r, Own: admin || r.Dto.Id == user.UserId)).Select(x => x.r.Dto with
        {
            PhotoUrl = photos.For(x.r.PhotoFileId), Phone = admin ? x.r.Dto.Phone : null, Email = x.Own ? x.r.Dto.Email : "", MeetingUrl = x.Own ? x.r.Dto.MeetingUrl : null,
            EmployeeCode = x.Own ? x.r.Dto.EmployeeCode : null, JoinedOn = x.Own ? x.r.Dto.JoinedOn : null, Qualifications = x.Own ? x.r.Dto.Qualifications : [],
        }).ToList();
    }

    public async Task<CreatedPersonResponse> CreateTeacherAsync(CreateTeacherRequest r, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        await EnsureCapacityAsync(UserRole.Teacher, ct);
        var t = await TenantAsync(ct);
        // Account and profile are created atomically.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var account = await accounts.CreateAsync(t.Id, r.Email, Text.Required(r.FullName, "fullName", 150), UserRole.Teacher, TimeZoneOr(r.TimeZoneId, t.DefaultTimeZoneId), null, false, ct);
        var teacher = new Teacher { Id = account.UserId, EmployeeCode = Text.Optional(r.EmployeeCode, "employeeCode", 50), Specialisations = Text.Optional(r.Specialisations, "specialisations", 500), Bio = Text.Optional(r.Bio, "bio", 2000) };
        ApplyTeacherDetails(teacher, r.Phone, r.ExperienceYears, r.Languages, r.JoinedOn);
        teacher.MeetingUrl = Text.OptionalUrl(r.MeetingUrl, "meetingUrl");
        db.Teachers.Add(teacher);
        if (r.Qualifications is not null) ReplaceQualifications(teacher, [], r.Qualifications);
        if (r.SubjectIds is not null) await ReplaceTeacherSubjectsAsync(teacher.Id, r.SubjectIds, ct);
        audit.Record("teacher.created", "Teacher", account.UserId, r.FullName);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new CreatedPersonResponse(account.UserId, account.TemporaryPassword!);
    }

    public async Task UpdateTeacherAsync(Guid id, UpdateTeacherRequest r, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var t = await db.Teachers.Include(x => x.User).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Teacher");
        if (r.Status == PersonStatus.OnHold) throw RequestValidationException.For("status", "On hold is for students. Use Inactive for a teacher.");
        EnsureNotDeletingByEdit(t.Status, r.Status);
        if (r.Status == PersonStatus.Active && t.Status != PersonStatus.Active) await EnsureCapacityAsync(UserRole.Teacher, ct);
        t.User!.FullName = Text.Required(r.FullName, "fullName", 150);
        t.User.TimeZoneId = TimeZoneOr(r.TimeZoneId, t.User.TimeZoneId);
        t.EmployeeCode = Text.Optional(r.EmployeeCode, "employeeCode", 50);
        t.Specialisations = Text.Optional(r.Specialisations, "specialisations", 500);
        t.Bio = Text.Optional(r.Bio, "bio", 2000);
        ApplyTeacherDetails(t, r.Phone, r.ExperienceYears, r.Languages, r.JoinedOn);
        if (r.MeetingUrl is not null) t.MeetingUrl = Text.OptionalUrl(r.MeetingUrl, "meetingUrl");
        if (r.Qualifications is not null)
            ReplaceQualifications(t, await db.TeacherQualifications.Where(x => x.TeacherId == t.Id).ToListAsync(ct), r.Qualifications);
        if (r.SubjectIds is not null) await ReplaceTeacherSubjectsAsync(t.Id, r.SubjectIds, ct);
        if (t.Status != r.Status)
        {
            t.Status = r.Status;
            await accounts.SetActiveAsync(t.Id, r.Status == PersonStatus.Active, ct);
            audit.Record("teacher.status", "Teacher", t.Id, r.Status.ToString());
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A teacher's own class link, which every class of theirs without its own link is joined at.</summary>
    public async Task<ClassLinkDto> MyClassLinkAsync(CancellationToken ct)
    {
        if (!access.IsTeacher) throw new ForbiddenException();
        return new ClassLinkDto(await db.Teachers.Where(t => t.Id == user.UserId).Select(t => t.MeetingUrl).FirstOrDefaultAsync(ct));
    }

    public async Task<ClassLinkDto> SetMyClassLinkAsync(ClassLinkDto r, CancellationToken ct)
    {
        if (!access.IsTeacher) throw new ForbiddenException();
        var t = await db.Teachers.FirstOrDefaultAsync(x => x.Id == user.UserId, ct) ?? throw new NotFoundException("Teacher");
        t.MeetingUrl = Text.OptionalUrl(r.MeetingUrl, "meetingUrl");
        audit.Record("teacher.class-link", "Teacher", t.Id, t.MeetingUrl is null ? "removed" : "set");
        await db.SaveChangesAsync(ct);
        return new ClassLinkDto(t.MeetingUrl);
    }

    // A "whole subject" covers every class of every syllabus (default catalogue: 3 syllabi × 12 classes, ~36–50 class
    // subjects per name), so a teacher of three subjects can easily need 150 links. The cap only stops runaway requests.
    public const int MaxTeacherSubjects = 400, MaxQualifications = 20;

    private static string? Phone(string? value, string field)
    {
        var phone = Text.Optional(value, field, 30);
        if (phone is not null && !System.Text.RegularExpressions.Regex.IsMatch(phone, @"^\+?[0-9 ()\-]{6,30}$"))
            throw RequestValidationException.For(field, "Enter a phone number with digits only (an optional + at the start).");
        return phone;
    }

    private void ApplyStudentContact(Student s, string? phone, string? guardianName, string? guardianPhone, DateOnly? joinedOn)
    {
        s.Phone = Phone(phone, "phone");
        s.GuardianName = Text.Optional(guardianName, "guardianName", 150);
        s.GuardianPhone = Phone(guardianPhone, "guardianPhone");
        if (joinedOn is { } j && j > DateOnly.FromDateTime(clock.UtcNow).AddYears(1)) throw RequestValidationException.For("joinedOn", "The joining date is too far in the future.");
        s.JoinedOn = joinedOn;
    }

    private void ApplyTeacherDetails(Teacher t, string? phone, int? experienceYears, string? languages, DateOnly? joinedOn)
    {
        t.Phone = Phone(phone, "phone");
        if (experienceYears is < 0 or > 60) throw RequestValidationException.For("experienceYears", "Experience must be between 0 and 60 years.");
        t.ExperienceYears = experienceYears;
        t.Languages = Text.Optional(languages, "languages", 200);
        if (joinedOn is { } j && j > DateOnly.FromDateTime(clock.UtcNow).AddYears(1)) throw RequestValidationException.For("joinedOn", "The joining date is too far in the future.");
        t.JoinedOn = joinedOn;
    }

    private void ReplaceQualifications(Teacher t, List<TeacherQualification> existing, List<TeacherQualificationDto> wanted)
    {
        if (wanted.Count > MaxQualifications) throw RequestValidationException.For("qualifications", $"Add at most {MaxQualifications} qualifications.");
        var year = clock.UtcNow.Year;
        var rows = wanted.Select((q, i) =>
        {
            if (q.Year is { } y && (y < 1950 || y > year + 1)) throw RequestValidationException.For("qualifications", $"Check the year of “{q.Title}”.");
            return new TeacherQualification { TeacherId = t.Id, Title = Text.Required(q.Title, "qualifications", 150), Institution = Text.Optional(q.Institution, "qualifications", 150), Year = q.Year, SortOrder = i };
        }).ToList();
        db.TeacherQualifications.RemoveRange(existing);
        db.TeacherQualifications.AddRange(rows);
        if (existing.Count > 0 || rows.Count > 0) audit.Record("teacher.qualifications_updated", "Teacher", t.Id, $"{rows.Count} qualification(s)");
    }

    /// <summary>The subjects a teacher teaches: replaces the teacher's <see cref="TeacherSubject"/> links (same links as Academics).</summary>
    private async Task ReplaceTeacherSubjectsAsync(Guid teacherId, List<Guid> subjectIds, CancellationToken ct)
    {
        var wanted = subjectIds.Distinct().ToList();
        if (wanted.Count > MaxTeacherSubjects) throw RequestValidationException.For("subjectIds", $"Choose at most {MaxTeacherSubjects} subjects.");
        // Tenant-filtered: another institution's subject ids are simply not found.
        if (await db.Subjects.CountAsync(x => wanted.Contains(x.Id), ct) != wanted.Count)
            throw RequestValidationException.For("subjectIds", "One or more subjects were not found.");
        var current = await db.TeacherSubjects.Where(x => x.TeacherId == teacherId).ToListAsync(ct);
        var removed = current.Where(x => !wanted.Contains(x.SubjectId)).ToList();
        var added = wanted.Where(id => current.All(x => x.SubjectId != id)).ToList();
        db.TeacherSubjects.RemoveRange(removed);
        db.TeacherSubjects.AddRange(added.Select(id => new TeacherSubject { TeacherId = teacherId, SubjectId = id }));
        if (removed.Count > 0 || added.Count > 0)
            audit.Record("teacher.subjects_updated", "Teacher", teacherId, $"+{added.Count} −{removed.Count} subject(s)");
    }

    // ---------------- Students ----------------

    public async Task<PagedResult<StudentDto>> StudentsAsync(PersonQuery q, CancellationToken ct)
    {
        access.Require(Permissions.UsersView);
        var visible = await access.VisibleStudentIdsAsync(ct);
        var items = db.Students.Where(s => visible.Contains(s.Id));
        // Deleted students are hidden unless an admin asks for them (Students ▸ Deleted); nobody else can list them.
        if (q.Status == PersonStatus.Archived && !user.Has(Permissions.UsersManage)) throw new ForbiddenException();
        items = q.Status is { } st ? items.Where(s => s.Status == st) : items.Where(s => s.Status != PersonStatus.Archived);
        var byEmail = user.Has(Permissions.UsersManage); // only the admin finds somebody by their sign-in email
        if (!string.IsNullOrWhiteSpace(q.Search)) items = items.Where(s => s.User!.FullName.ToLower().Contains(q.Search.ToLowerInvariant()) || s.StudentCode.ToLower().Contains(q.Search.ToLowerInvariant()) || (byEmail && s.User.Email!.ToLower().Contains(q.Search.ToLowerInvariant())));
        var total = await items.CountAsync(ct);
        var rows = await items.OrderBy(s => s.User!.FullName).Skip((q.SafePage - 1) * q.SafePageSize).Take(q.SafePageSize)
            .Select(s => new
            {
                Dto = new StudentDto(s.Id, s.User!.FullName, s.User.Email!, s.StudentCode, s.GradeLevelId,
                    db.GradeLevels.Where(g => g.Id == s.GradeLevelId).Select(g => g.Name).FirstOrDefault(), s.SchoolName, s.Status, s.User.TimeZoneId, null,
                    s.CurriculumId, db.Curricula.Where(c => c.Id == s.CurriculumId).Select(c => c.Name).FirstOrDefault(), s.AcademicYearId, db.AcademicYears.Where(y => y.Id == s.AcademicYearId).Select(y => y.Name).FirstOrDefault(),
                    s.Phone, s.GuardianName, s.GuardianPhone, s.JoinedOn),
                s.User.PhotoFileId,
            })
            .ToListAsync(ct);
        // Child safety: student photos only go to admins and to teachers for students they teach (the visible set above).
        var showPhotos = access.IsAdmin || access.IsTeacher;
        var page = rows.Select(r => HideContactUnlessAdmin(r.Dto) with { PhotoUrl = showPhotos ? photos.For(r.PhotoFileId) : null }).ToList();
        return new PagedResult<StudentDto>(page, q.SafePage, q.SafePageSize, total);
    }

    /// <summary>Phone numbers, the sign-in email and the guardian's name are for the centre's admins only (least privilege).</summary>
    private StudentDto HideContactUnlessAdmin(StudentDto d) =>
        user.Has(Permissions.UsersManage) ? d : d with { Phone = null, GuardianName = null, GuardianPhone = null, Email = "" };

    /// <summary>
    /// Minimal directory (name and code only) for pickers: every active student for the admin, a teacher's own students
    /// for a teacher (the centre's full student list is not a teacher's to read).
    /// </summary>
    public async Task<IReadOnlyList<LookupItem>> StudentLookupAsync(string? search, CancellationToken ct)
    {
        if (!user.Has(Permissions.SessionsManageOwn)) throw new ForbiddenException();
        var q = db.Students.Where(s => s.Status == PersonStatus.Active);
        if (access.IsTeacher)
        {
            var own = access.StudentsTaughtBy(user.UserId);
            q = q.Where(s => own.Contains(s.Id));
        }
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(s => s.User!.FullName.Contains(search) || s.StudentCode.Contains(search));
        return await q.OrderBy(s => s.User!.FullName).Take(200).Select(s => new LookupItem(s.Id, s.User!.FullName, s.StudentCode)).ToListAsync(ct);
    }

    public async Task<StudentProfileDto> StudentProfileAsync(Guid id, CancellationToken ct)
    {
        await access.EnsureCanViewStudentAsync(id, ct);
        var row = await db.Students.Where(x => x.Id == id).Select(x => new
        {
            Dto = new StudentDto(x.Id, x.User!.FullName, x.User.Email!, x.StudentCode, x.GradeLevelId,
                db.GradeLevels.Where(g => g.Id == x.GradeLevelId).Select(g => g.Name).FirstOrDefault(), x.SchoolName, x.Status, x.User.TimeZoneId, null,
                x.CurriculumId, db.Curricula.Where(c => c.Id == x.CurriculumId).Select(c => c.Name).FirstOrDefault(), x.AcademicYearId, db.AcademicYears.Where(y => y.Id == x.AcademicYearId).Select(y => y.Name).FirstOrDefault(),
                x.Phone, x.GuardianName, x.GuardianPhone, x.JoinedOn, x.MentorTeacherId,
                // A deleted teacher is off every screen, so is no longer shown as the mentor.
                db.Teachers.Where(t => t.Id == x.MentorTeacherId && t.Status != PersonStatus.Archived).Select(t => t.User!.FullName).FirstOrDefault()),
            x.User.PhotoFileId,
        }).FirstAsync(ct);
        // The photo goes to the student, admins and their teachers only.
        var s = HideContactUnlessAdmin(row.Dto) with { PhotoUrl = access.IsAdmin || access.IsTeacher || id == user.UserId ? photos.For(row.PhotoFileId) : null };
        var courses = await db.CourseEnrolments.Where(e => e.StudentId == id && e.Status == EnrolmentStatus.Active).Select(e => new LookupItem(e.CourseId, e.Course!.Name, e.Course.Code)).ToListAsync(ct);
        var batches = await db.BatchEnrolments.Where(e => e.StudentId == id && e.Status == EnrolmentStatus.Active).Select(e => new LookupItem(e.BatchId, e.Batch!.Name, e.Batch.Code)).ToListAsync(ct);
        var arrangements = await db.ArrangementStudents.Where(a => a.StudentId == id && a.Status == EnrolmentStatus.Active)
            .Join(db.Arrangements, a => a.ArrangementId, x => x.Id, (a, x) => new LookupItem(x.Id, x.Title, x.Type.ToString())).ToListAsync(ct);
        var parents = access.IsAdmin
            ? await db.ParentLinks.Where(l => l.StudentId == id).Select(l => new LookupItem(l.ParentId, l.Parent!.User!.FullName, l.Relationship.ToString())).ToListAsync(ct)
            : [];
        return new StudentProfileDto(s, courses, batches, arrangements, parents, await progress.ForStudentAsync(id, ct));
    }

    public async Task<CreatedPersonResponse> CreateStudentAsync(CreateStudentRequest r, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        await EnsureCapacityAsync(UserRole.Student, ct);
        var code = Text.Required(r.StudentCode, "studentCode", 30);
        if (await db.Students.AnyAsync(s => s.StudentCode.ToLower() == code.ToLowerInvariant(), ct)) throw RequestValidationException.For("studentCode", "This student code is already in use.");
        if (r.GradeLevelId is { } g && !await db.GradeLevels.AnyAsync(x => x.Id == g, ct)) throw RequestValidationException.For("gradeLevelId", "Grade not found.");
        await EnsureAcademicRefsAsync(r.CurriculumId, r.AcademicYearId, ct);
        var t = await TenantAsync(ct);
        // Account and profile are created atomically.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var account = await accounts.CreateAsync(t.Id, r.Email, Text.Required(r.FullName, "fullName", 150), UserRole.Student, TimeZoneOr(r.TimeZoneId, t.DefaultTimeZoneId), null, false, ct);
        var student = new Student { Id = account.UserId, StudentCode = code, GradeLevelId = r.GradeLevelId, SchoolName = Text.Optional(r.SchoolName, "schoolName", 200), CurriculumId = r.CurriculumId, AcademicYearId = r.AcademicYearId };
        ApplyStudentContact(student, r.Phone, r.GuardianName, r.GuardianPhone, r.JoinedOn);
        db.Students.Add(student);
        audit.Record("student.created", "Student", account.UserId, code);

        // Admission extras, saved in the same transaction: tuition subjects, the goal they described, the last school result.
        if (r.SubjectIds is { Count: > 0 } subjectIds)
        {
            var wanted = subjectIds.Distinct().ToList();
            if (wanted.Count > Academics.StudentCurriculumService.MaxAssignedSubjects) throw RequestValidationException.For("subjectIds", "Too many subjects.");
            if (await db.Subjects.CountAsync(x => wanted.Contains(x.Id) && x.Status == CatalogStatus.Active, ct) != wanted.Count)
                throw RequestValidationException.For("subjectIds", "One or more subjects were not found.");
            db.StudentSubjects.AddRange(wanted.Select(id => new StudentSubject { StudentId = student.Id, SubjectId = id, AddedByUserId = user.UserId }));
            audit.Record("student.subjects_updated", "Student", student.Id, $"{wanted.Count} tuition subject(s) at admission");
        }
        if (Text.Optional(r.Goals, "goals", 2000) is { } goals)
            db.StudentNotes.Add(new StudentNote { StudentId = student.Id, Kind = StudentNoteKind.Goal, Text = goals, AuthorUserId = user.UserId });
        if (r.SchoolReport is { } report) await schoolReports.BuildAsync(student.Id, report, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new CreatedPersonResponse(account.UserId, account.TemporaryPassword!);
    }

    public async Task UpdateStudentAsync(Guid id, UpdateStudentRequest r, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var s = await db.Students.Include(x => x.User).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Student");
        var code = Text.Required(r.StudentCode, "studentCode", 30);
        if (!string.Equals(code, s.StudentCode, StringComparison.OrdinalIgnoreCase) && await db.Students.AnyAsync(x => x.StudentCode.ToLower() == code.ToLowerInvariant() && x.Id != s.Id, ct)) throw RequestValidationException.For("studentCode", "This student code is already in use.");
        if (r.GradeLevelId is { } g && !await db.GradeLevels.AnyAsync(x => x.Id == g, ct)) throw RequestValidationException.For("gradeLevelId", "Grade not found.");
        await EnsureAcademicRefsAsync(r.CurriculumId, r.AcademicYearId, ct);
        EnsureNotDeletingByEdit(s.Status, r.Status);
        if (r.Status == PersonStatus.Active && s.Status is not (PersonStatus.Active or PersonStatus.OnHold)) await EnsureCapacityAsync(UserRole.Student, ct);
        s.User!.FullName = Text.Required(r.FullName, "fullName", 150);
        s.User.TimeZoneId = TimeZoneOr(r.TimeZoneId, s.User.TimeZoneId);
        s.StudentCode = code;
        s.GradeLevelId = r.GradeLevelId;
        s.SchoolName = Text.Optional(r.SchoolName, "schoolName", 200);
        s.CurriculumId = r.CurriculumId;
        s.AcademicYearId = r.AcademicYearId;
        ApplyStudentContact(s, r.Phone, r.GuardianName, r.GuardianPhone, r.JoinedOn);
        if (s.Status != r.Status)
        {
            s.Status = r.Status;
            // A student on hold keeps their sign-in (notes, results, fees); only booking new classes is paused.
            await accounts.SetActiveAsync(s.Id, r.Status is PersonStatus.Active or PersonStatus.OnHold, ct);
            audit.Record("student.status", "Student", s.Id, r.Status.ToString());
        }
        await db.SaveChangesAsync(ct);
    }

    // ---------------- Deleting students and teachers ----------------
    //
    // "Delete" removes a person for good only when nothing was ever recorded for them (e.g. admitted by mistake): their
    // set-up rows (subjects, notes, availability, rates…) and the account go in one transaction. Anything that is history
    // — classes, attendance, fees, salary, exams, messages — is protected by restrict foreign keys; if the database refuses,
    // the transaction is rolled back and the person is archived instead: sign-in blocked, hidden from lists and pickers,
    // and every record kept for fees, salary and reports. An archived person can be restored by setting them Active again.

    public async Task<RemovePersonResponse> DeleteStudentAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var s = await db.Students.Include(x => x.User).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Student");
        var now = clock.UtcNow;
        var upcoming = await db.SessionParticipants.CountAsync(p => p.StudentId == id && p.Status == ParticipantStatus.Active && p.Session!.EndUtc > now
            && (p.Session.Status == SessionStatus.Scheduled || p.Session.Status == SessionStatus.Live), ct);
        if (upcoming > 0)
            throw new DomainException($"{s.User!.FullName} has {upcoming} upcoming class{(upcoming == 1 ? "" : "es")}. Cancel {(upcoming == 1 ? "it" : "them")} in the calendar first, then delete.", "has_upcoming_classes");
        var name = s.User!.FullName;

        var deleted = await TryDeleteForeverAsync(async () =>
        {
            await db.StudentSchoolMarks.Where(m => db.StudentSchoolReports.Any(r => r.Id == m.ReportId && r.StudentId == id)).ExecuteDeleteAsync(ct);
            await db.StudentSchoolReports.Where(x => x.StudentId == id).ExecuteDeleteAsync(ct);
            await db.StudentSubjects.Where(x => x.StudentId == id).ExecuteDeleteAsync(ct);
            await db.StudentNotes.Where(x => x.StudentId == id).ExecuteDeleteAsync(ct);
            await db.LearningNeeds.Where(x => x.StudentId == id).ExecuteDeleteAsync(ct);
            await db.ParentLinks.Where(x => x.StudentId == id).ExecuteDeleteAsync(ct);
            await db.CourseEnrolments.Where(x => x.StudentId == id).ExecuteDeleteAsync(ct);
            await db.BatchEnrolments.Where(x => x.StudentId == id).ExecuteDeleteAsync(ct);
            await db.ArrangementStudents.Where(x => x.StudentId == id).ExecuteDeleteAsync(ct);
            await db.Students.Where(x => x.Id == id).ExecuteDeleteAsync(ct);
            await db.Users.Where(x => x.Id == id).ExecuteDeleteAsync(ct);
        }, "student.deleted", "Student", id, $"{name} ({s.StudentCode})", ct);
        if (deleted) return new RemovePersonResponse(true, $"{name} was deleted.");

        if (s.Status != PersonStatus.Archived)
        {
            s.Status = PersonStatus.Archived;
            // Loose ends that would otherwise keep acting for someone who is gone.
            await db.ClassChangeRequests.Where(x => x.StudentId == id && x.Status == ClassChangeStatus.Pending)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, ClassChangeStatus.Withdrawn).SetProperty(x => x.ResponseNote, "The student was deleted."), ct);
            await db.OutboundMessages.Where(x => x.StudentId == id && x.Status == Domain.Platform.OutboundStatus.Pending)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, Domain.Platform.OutboundStatus.Skipped).SetProperty(x => x.Error, "The student was deleted"), ct);
            await ArchiveAccountAsync(id, "student.archived", "Student", ct);
            // Best effort after the delete is saved: a gateway problem never undoes it (the link then stays watched).
            try { await paymentLinks.CloseForStudentAsync(id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Open payment links of deleted student {Student} could not be closed", id); }
        }
        return new RemovePersonResponse(false, $"{name} was deleted: they can no longer sign in and are removed from every list, class, fee and report screen. Their full record is kept under Students ▸ Deleted, where you can also restore them.");
    }

    public async Task<RemovePersonResponse> DeleteTeacherAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var t = await db.Teachers.Include(x => x.User).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Teacher");
        var now = clock.UtcNow;
        var upcoming = await db.Sessions.CountAsync(x => x.TeacherId == id && x.EndUtc > now && (x.Status == SessionStatus.Scheduled || x.Status == SessionStatus.Live), ct);
        if (upcoming > 0)
            throw new DomainException($"{t.User!.FullName} has {upcoming} upcoming class{(upcoming == 1 ? "" : "es")}. Give {(upcoming == 1 ? "it" : "them")} to another teacher or cancel {(upcoming == 1 ? "it" : "them")} in the calendar first, then delete.", "has_upcoming_classes");
        var name = t.User!.FullName;

        var deleted = await TryDeleteForeverAsync(async () =>
        {
            await db.TeacherSubjects.Where(x => x.TeacherId == id).ExecuteDeleteAsync(ct);
            await db.TeacherQualifications.Where(x => x.TeacherId == id).ExecuteDeleteAsync(ct);
            await db.TeacherAvailability.Where(x => x.TeacherId == id).ExecuteDeleteAsync(ct);
            await db.TeacherPayRates.Where(x => x.TeacherId == id).ExecuteDeleteAsync(ct);
            await db.Teachers.Where(x => x.Id == id).ExecuteDeleteAsync(ct);
            await db.Users.Where(x => x.Id == id).ExecuteDeleteAsync(ct);
        }, "teacher.deleted", "Teacher", id, name, ct);
        if (deleted) return new RemovePersonResponse(true, $"{name} was deleted.");

        if (t.Status != PersonStatus.Archived)
        {
            t.Status = PersonStatus.Archived;
            await db.ClassChangeRequests.Where(x => x.TeacherId == id && x.Status == ClassChangeStatus.Pending)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, ClassChangeStatus.Declined).SetProperty(x => x.ResponseNote, "The teacher was deleted."), ct);
            // Open doubts go back to "nobody yet" so an admin or another teacher picks them up.
            await db.Doubts.Where(x => x.AssignedTeacherId == id && x.Status != Domain.Doubts.DoubtStatus.Resolved)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.AssignedTeacherId, (Guid?)null), ct);
            await ArchiveAccountAsync(id, "teacher.archived", "Teacher", ct);
        }
        return new RemovePersonResponse(false, $"{name} was deleted: they can no longer sign in and are removed from every list, class, salary and report screen. Their full record is kept under Teachers ▸ Deleted, where you can also restore them.");
    }

    /// <summary>Brings a deleted student back as Active: they can sign in again and return to every list.</summary>
    public async Task RestoreStudentAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var s = await db.Students.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Student");
        if (s.Status != PersonStatus.Archived) throw new ConflictException("This student is not deleted.", "not_deleted");
        await EnsureCapacityAsync(UserRole.Student, ct);
        s.Status = PersonStatus.Active;
        await accounts.SetActiveAsync(id, true, ct);
        audit.Record("student.restored", "Student", id, "Restored by admin");
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Brings a deleted teacher back as Active: they can sign in again and return to every list.</summary>
    public async Task RestoreTeacherAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var t = await db.Teachers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Teacher");
        if (t.Status != PersonStatus.Archived) throw new ConflictException("This teacher is not deleted.", "not_deleted");
        await EnsureCapacityAsync(UserRole.Teacher, ct);
        t.Status = PersonStatus.Active;
        await accounts.SetActiveAsync(id, true, ct);
        audit.Record("teacher.restored", "Teacher", id, "Restored by admin");
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Deleting is done with Delete only (it checks upcoming classes and closes loose ends); the edit form cannot set the
    /// Deleted status. Setting a deleted person to another status restores them.
    /// </summary>
    private static void EnsureNotDeletingByEdit(PersonStatus current, PersonStatus wanted)
    {
        if (wanted == PersonStatus.Archived && current != PersonStatus.Archived)
            throw RequestValidationException.For("status", "Use Delete to remove this person.");
    }

    /// <summary>Runs the deletes in one transaction. A foreign-key refusal (the person has history) rolls everything back and returns false.</summary>
    private async Task<bool> TryDeleteForeverAsync(Func<Task> deleteRows, string auditAction, string entity, Guid id, string summary, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await deleteRows();
        }
        catch (Exception ex) when (IsForeignKeyViolation(ex))
        {
            await tx.RollbackAsync(ct);
            return false;
        }
        audit.Record(auditAction, entity, id, summary);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Blocks sign-in (and signs out every session) for a person being archived, and saves.</summary>
    private async Task ArchiveAccountAsync(Guid id, string auditAction, string entity, CancellationToken ct)
    {
        await accounts.SetActiveAsync(id, false, ct);
        audit.Record(auditAction, entity, id, "Deleted by admin; archived because records exist");
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// A row still referenced by history: PostgreSQL 23001 (restrict_violation, our ON DELETE RESTRICT keys) or 23503
    /// (foreign_key_violation, NO ACTION keys), however the provider wraps it.
    /// </summary>
    private static bool IsForeignKeyViolation(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is System.Data.Common.DbException { SqlState: "23001" or "23503" }) return true;
        return false;
    }

    // Tenant filters make another institution's ids look missing, so these are plain validation errors.
    private async Task EnsureAcademicRefsAsync(Guid? curriculumId, Guid? academicYearId, CancellationToken ct)
    {
        if (curriculumId is { } c && !await db.Curricula.AnyAsync(x => x.Id == c, ct)) throw RequestValidationException.For("curriculumId", "Curriculum not found.");
        if (academicYearId is { } y && !await db.AcademicYears.AnyAsync(x => x.Id == y, ct)) throw RequestValidationException.For("academicYearId", "Academic year not found.");
    }

    /// <summary>Admin-only credential re-issue. The temporary password is returned once and audited without its value.</summary>
    public async Task<TemporaryPasswordResponse> ResetStudentPasswordAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var s = await db.Students.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Student");
        var password = await accounts.ResetPasswordAsync(s.Id, ct);
        audit.Record("student.password_reset", "Student", s.Id, s.StudentCode);
        await db.SaveChangesAsync(ct);
        return new TemporaryPasswordResponse(password);
    }

    public async Task<TemporaryPasswordResponse> ResetTeacherPasswordAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var t = await db.Teachers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Teacher");
        var password = await accounts.ResetPasswordAsync(t.Id, ct);
        audit.Record("teacher.password_reset", "Teacher", t.Id, t.EmployeeCode);
        await db.SaveChangesAsync(ct);
        return new TemporaryPasswordResponse(password);
    }

    // ---------------- Parents ----------------

    // Parents sign in (owner decision 2026-12-29) to read about their own child. The admin creates the account, usually
    // while admitting the student, and hands over a one-time password. Only a verified link shows a child to a parent.

    private IQueryable<ParentAccountDto> ProjectParents(IQueryable<Parent> q) =>
        q.Select(p => new ParentAccountDto(p.Id, p.User!.FullName, p.User.Email!, p.User.IsActive, p.User.LastLoginAtUtc,
            db.ParentLinks.Where(l => l.ParentId == p.Id && l.Student!.Status != PersonStatus.Archived)
                .Select(l => new ChildLinkDto(l.Id, l.StudentId, l.Student!.User!.FullName, l.Relationship, l.IsVerified)).ToList()));

    public async Task<PagedResult<ParentAccountDto>> ParentsAsync(PersonQuery q, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var items = db.Parents.AsQueryable();
        if (!string.IsNullOrWhiteSpace(q.Search)) items = items.Where(p => p.User!.FullName.ToLower().Contains(q.Search.ToLowerInvariant()) || p.User.Email!.ToLower().Contains(q.Search.ToLowerInvariant()));
        var total = await items.CountAsync(ct);
        var page = await ProjectParents(items.OrderBy(p => p.User!.FullName).Skip((q.SafePage - 1) * q.SafePageSize).Take(q.SafePageSize)).ToListAsync(ct);
        return new PagedResult<ParentAccountDto>(page, q.SafePage, q.SafePageSize, total);
    }

    /// <summary>The parents who can sign in for one student (admins only).</summary>
    public async Task<List<ParentAccountDto>> ParentsOfAsync(Guid studentId, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        if (!await db.Students.AnyAsync(s => s.Id == studentId, ct)) throw new NotFoundException("Student");
        return await ProjectParents(db.Parents.Where(p => db.ParentLinks.Any(l => l.ParentId == p.Id && l.StudentId == studentId)).OrderBy(p => p.User!.FullName)).ToListAsync(ct);
    }

    /// <summary>
    /// Creates a parent's sign-in with a one-time password. With a student, the child is linked in the same transaction
    /// (the admin who admits a student knows whose parent this is), so there is never an account that sees nobody.
    /// </summary>
    public async Task<CreatedPersonResponse> CreateParentAsync(CreateParentAccountRequest r, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var t = await TenantAsync(ct);
        if (!Enum.IsDefined(r.Relationship)) throw RequestValidationException.For("relationship", "Choose the relationship from the list.");
        if (r.StudentId is { } sid && !await db.Students.AnyAsync(s => s.Id == sid && s.Status != PersonStatus.Archived, ct))
            throw RequestValidationException.For("studentId", "Student not found.");
        // Account, profile and link are created atomically.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var name = Text.Required(r.FullName, "fullName", 150);
        var account = await accounts.CreateAsync(t.Id, r.Email, name, UserRole.Parent, t.DefaultTimeZoneId, null, false, ct);
        db.Parents.Add(new Parent { Id = account.UserId });
        audit.Record("parent.created", "Parent", account.UserId, name);
        if (r.StudentId is { } studentId)
        {
            db.ParentLinks.Add(new ParentStudentLink { ParentId = account.UserId, StudentId = studentId, Relationship = r.Relationship, IsVerified = true, VerifiedAtUtc = clock.UtcNow, VerifiedByUserId = user.UserId });
            audit.Record("parent.link", "Student", studentId, $"{name} ({r.Relationship}) verified=True");
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new CreatedPersonResponse(account.UserId, account.TemporaryPassword!);
    }

    private async Task<AppUser> ParentAccountAsync(Guid id, CancellationToken ct) =>
        await db.Users.FirstOrDefaultAsync(u => u.Id == id && u.Role == UserRole.Parent && db.Parents.Any(p => p.Id == id), ct) ?? throw new NotFoundException("Parent");

    /// <summary>Renames a parent or switches their sign-in off or on. Switched off, they are signed out everywhere.</summary>
    public async Task UpdateParentAsync(Guid id, UpdateParentRequest r, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var parent = await ParentAccountAsync(id, ct);
        var name = Text.Required(r.FullName, "fullName", 150);
        if (parent.FullName != name)
        {
            audit.Record("parent.renamed", "Parent", id, $"{parent.FullName} → {name}");
            parent.FullName = name;
        }
        if (parent.IsActive != r.IsActive)
        {
            await accounts.SetActiveAsync(id, r.IsActive, ct);
            // Switched on again: whatever password the account had before stops working. The admin issues a new
            // one-time password (Reset password), which the parent must change.
            if (r.IsActive) await accounts.ResetPasswordAsync(id, ct);
            audit.Record("parent.status", "Parent", id, r.IsActive ? "Active" : "Inactive");
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<TemporaryPasswordResponse> ResetParentPasswordAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        await ParentAccountAsync(id, ct);
        var password = await accounts.ResetPasswordAsync(id, ct);
        audit.Record("parent.password_reset", "Parent", id, null);
        await db.SaveChangesAsync(ct);
        return new TemporaryPasswordResponse(password);
    }

    /// <summary>
    /// Removes a parent's sign-in. A parent who rated a teacher or asked the centre for something is on record there, so
    /// that account is switched off and unlinked from every child instead; one who did nothing is deleted for good.
    /// </summary>
    public async Task<RemovePersonResponse> DeleteParentAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var parent = await ParentAccountAsync(id, ct);
        var name = parent.FullName;
        var deleted = await TryDeleteForeverAsync(async () =>
        {
            await db.ParentLinks.Where(x => x.ParentId == id).ExecuteDeleteAsync(ct);
            await db.Parents.Where(x => x.Id == id).ExecuteDeleteAsync(ct);
            await db.Users.Where(x => x.Id == id).ExecuteDeleteAsync(ct);
        }, "parent.deleted", "Parent", id, name, ct);
        if (deleted) return new RemovePersonResponse(true, $"{name} was deleted.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var unlinked = await db.ParentLinks.Where(x => x.ParentId == id).ExecuteDeleteAsync(ct);
        await accounts.SetActiveAsync(id, false, ct);
        audit.Record("parent.deactivated", "Parent", id, $"Deleted by admin; kept because their name is on records. Unlinked from {unlinked} child(ren)");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new RemovePersonResponse(false, $"{name} rated a teacher or asked the centre for something, so the account was switched off instead: they can no longer sign in or see any child.");
    }

    public async Task<Guid> LinkChildAsync(Guid parentId, LinkChildRequest r, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        if (!await db.Parents.AnyAsync(p => p.Id == parentId, ct)) throw new NotFoundException("Parent");
        if (!await db.Students.AnyAsync(s => s.Id == r.StudentId && s.Status != PersonStatus.Archived, ct)) throw RequestValidationException.For("studentId", "Student not found.");
        if (!Enum.IsDefined(r.Relationship)) throw RequestValidationException.For("relationship", "Choose the relationship from the list.");
        var link = await db.ParentLinks.FirstOrDefaultAsync(l => l.ParentId == parentId && l.StudentId == r.StudentId, ct);
        if (link is null) db.ParentLinks.Add(link = new ParentStudentLink { ParentId = parentId, StudentId = r.StudentId });
        link.Relationship = r.Relationship;
        if (r.Verified && !link.IsVerified) { link.IsVerified = true; link.VerifiedAtUtc = clock.UtcNow; link.VerifiedByUserId = user.UserId; }
        if (!r.Verified) { link.IsVerified = false; link.VerifiedAtUtc = null; }
        audit.Record("parent.link", "ParentStudentLink", link.Id, $"{parentId} -> {r.StudentId} verified={r.Verified}");
        await db.SaveChangesAsync(ct);
        return link.Id;
    }

    public async Task UnlinkChildAsync(Guid parentId, Guid linkId, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var link = await db.ParentLinks.FirstOrDefaultAsync(l => l.Id == linkId && l.ParentId == parentId, ct) ?? throw new NotFoundException("Link");
        db.ParentLinks.Remove(link);
        audit.Record("parent.unlink", "ParentStudentLink", link.Id, $"{parentId} -/-> {link.StudentId}");
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<LookupItem>> MyChildrenAsync(CancellationToken ct)
    {
        var ids = await access.ChildIdsAsync(ct);
        return await db.Students.Where(s => ids.Contains(s.Id)).OrderBy(s => s.User!.FullName).Select(s => new LookupItem(s.Id, s.User!.FullName, s.StudentCode)).ToListAsync(ct);
    }
}
