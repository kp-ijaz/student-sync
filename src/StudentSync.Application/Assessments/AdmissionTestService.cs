using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Contracts;
using StudentSync.Domain.Academics;
using StudentSync.Domain.Assessments;
using StudentSync.Domain.Common;
using StudentSync.Domain.Communication;
using StudentSync.Domain.Identity;
using StudentSync.Domain.People;

namespace StudentSync.Application.Assessments;

/// <summary>
/// The admission test (owner request 2027-01-02): choice questions a newly admitted student answers once, against the
/// clock, before their classes begin. The admin keeps a paper per class, adds or uploads its questions and marks every
/// right answer, then sends the paper to the student. Sending copies the questions into an exam of the student's own
/// (<see cref="ExamPurpose.Admission"/>), so the timer, saving and marking are the exam engine's: the server owns the
/// clock, and the test is marked the moment it is handed in. The marks and every answer are then open to the student,
/// their linked parents and the admins, and to nobody else (a teacher included).
/// </summary>
public sealed class AdmissionTestService(IAppDbContext db, ICurrentUser user, AccessPolicy access, ExamService exams, NotificationService notify, AuditService audit, IClock clock)
{
    /// <summary>The test is for new admissions: it can be sent within this many days of the student's account being made.</summary>
    public const int NewAdmissionDays = 60;
    public const int DefaultMinutes = 20;
    /// <summary>How long a sent test waits to be taken, unless the admin chooses another last day (at most <see cref="MaxOpenDays"/>).</summary>
    public const int DefaultOpenDays = 7;
    public const int MaxOpenDays = 30;
    public const int MaxQuestionsPerPaper = 200;

    private void EnsureAdmin()
    {
        if (!access.IsAdmin) throw new ForbiddenException("Admission tests are the admin's.");
    }

    private IQueryable<Exam> Tests => db.Exams.Where(e => e.Purpose == ExamPurpose.Admission);

    // ---------------- Papers ----------------

    public async Task<IReadOnlyList<AdmissionPaperDto>> PapersAsync(CancellationToken ct)
    {
        EnsureAdmin();
        await EnsureStarterAsync(ct);
        return await db.AdmissionPapers.Where(p => !p.IsArchived)
            .OrderBy(p => db.GradeLevels.Where(g => g.Id == p.GradeLevelId).Select(g => g.SortOrder).FirstOrDefault()).ThenBy(p => p.Title)
            .Select(p => new AdmissionPaperDto(p.Id, p.Title, p.GradeLevelId,
                db.GradeLevels.Where(g => g.Id == p.GradeLevelId).Select(g => g.Name).First(), p.CurriculumId,
                db.Curricula.Where(c => c.Id == p.CurriculumId).Select(c => c.Name).FirstOrDefault(), p.DurationMinutes,
                p.Questions.Count, p.Questions.Sum(q => (decimal?)q.Marks) ?? 0,
                db.Exams.Count(e => e.AdmissionPaperId == p.Id),
                db.Exams.Count(e => e.AdmissionPaperId == p.Id && db.ExamAttempts.Any(a => a.ExamId == e.Id && a.Status != AttemptStatus.InProgress)),
                p.Questions.Count > 0 && !p.Questions.Any(q => !q.Question!.Options.Any(o => o.IsCorrect)),
                p.Questions.Count(q => !q.Question!.Options.Any(o => o.IsCorrect))))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Adds the centre's own question lists as papers, once per institute (a retired one is not added again). A list
    /// waits while its class is not in the catalogue. The questions arrive without a right answer: the admin ticks them.
    /// Safe to call any number of times, also at the same moment.
    /// </summary>
    private async Task EnsureStarterAsync(CancellationToken ct)
    {
        var have = await db.AdmissionPapers.Where(p => p.BuiltInKey != null).Select(p => p.BuiltInKey!).ToListAsync(ct);
        var missing = StarterAdmissionPapers.All.Where(s => !have.Contains(s.Key)).ToList();
        if (missing.Count == 0) return;
        var grades = await db.GradeLevels.OrderBy(g => g.SortOrder).Select(g => new { g.Id, g.Name }).ToListAsync(ct);
        var subjects = await db.Subjects.Where(s => s.Status == CatalogStatus.Active)
            .OrderBy(s => s.Course!.Name).ThenBy(s => s.Name).Select(s => new { s.Id, s.Name, s.Course!.GradeLevelId }).ToListAsync(ct);
        if (subjects.Count == 0) return;
        var added = new List<AdmissionPaper>();
        foreach (var starter in missing)
        {
            var grade = grades.FirstOrDefault(g => StarterAdmissionPapers.IsClass(g.Name, starter.Class));
            if (grade is null) continue;
            var paper = new AdmissionPaper { Title = starter.Title, Instructions = StarterAdmissionPapers.Instructions, GradeLevelId = grade.Id, DurationMinutes = DefaultMinutes, BuiltInKey = starter.Key };
            var order = 0;
            foreach (var section in starter.Sections())
            {
                // The subject of this class with that name (or a name centres use for it); failing that the same name in
                // another class, then any subject of the class. The admin can change it on the question.
                var names = StarterAdmissionPapers.NamesFor(StarterAdmissionPapers.SubjectOf(section.Heading));
                var ofClass = subjects.Where(s => s.GradeLevelId == grade.Id).ToList();
                var subject = names.Select(n => ofClass.FirstOrDefault(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(s => s is not null)
                    ?? names.Select(n => subjects.FirstOrDefault(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(s => s is not null)
                    ?? ofClass.FirstOrDefault() ?? subjects[0];
                foreach (var q in section.Questions)
                {
                    var question = new Question
                    {
                        SubjectId = subject.Id, AdmissionOnly = true, Stem = q.Stem, DefaultMarks = 1, Type = TypeFor(q.Options, 1),
                        Options = q.Options.Select((o, i) => new QuestionOption { Text = o, SortOrder = i }).ToList(),
                    };
                    db.Questions.Add(question);
                    paper.Questions.Add(new AdmissionPaperQuestion { QuestionId = question.Id, Question = question, SortOrder = order++, Marks = 1 });
                }
            }
            db.AdmissionPapers.Add(paper);
            added.Add(paper);
        }
        if (added.Count == 0) return;
        audit.Record("admission_paper.starters_added", "AdmissionPaper", null, string.Join(", ", added.Select(p => p.Title)));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // Someone else added them at the same moment (unique key): drop ours.
            foreach (var p in added)
            {
                db.Questions.RemoveRange(p.Questions.Select(q => q.Question!));
                db.AdmissionPapers.Remove(p);
            }
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task<AdmissionPaper> PaperAsync(Guid id, CancellationToken ct)
    {
        EnsureAdmin();
        return await db.AdmissionPapers.Include(p => p.Questions).FirstOrDefaultAsync(p => p.Id == id && !p.IsArchived, ct) ?? throw new NotFoundException("Paper");
    }

    public async Task<AdmissionPaperDetailDto> GetPaperAsync(Guid id, CancellationToken ct)
    {
        var p = await PaperAsync(id, ct);
        var questions = await db.AdmissionPaperQuestions.Where(q => q.PaperId == id).OrderBy(q => q.SortOrder)
            .Select(q => new AdmissionQuestionDto(q.Id, q.Question!.SubjectId, db.Subjects.Where(s => s.Id == q.Question.SubjectId).Select(s => s.Name).First(),
                q.Question.Stem, q.Question.Options.OrderBy(o => o.SortOrder).Select(o => new AdmissionOptionDto(o.Text, o.IsCorrect)).ToList(), q.Marks, q.SortOrder))
            .ToListAsync(ct);
        return new AdmissionPaperDetailDto(p.Id, p.Title, p.Instructions, p.GradeLevelId,
            await db.GradeLevels.Where(g => g.Id == p.GradeLevelId).Select(g => g.Name).FirstAsync(ct), p.CurriculumId, p.DurationMinutes,
            questions, questions.Sum(q => q.Marks), await db.Exams.CountAsync(e => e.AdmissionPaperId == id, ct));
    }

    public async Task<Guid> SavePaperAsync(Guid? id, SaveAdmissionPaperRequest r, CancellationToken ct)
    {
        EnsureAdmin();
        if (!await db.GradeLevels.AnyAsync(g => g.Id == r.GradeLevelId, ct)) throw RequestValidationException.For("gradeLevelId", "Choose the class this paper is for.");
        if (r.CurriculumId is { } cu && !await db.Curricula.AnyAsync(c => c.Id == cu, ct)) throw RequestValidationException.For("curriculumId", "Syllabus not found.");
        if (r.DurationMinutes is < 1 or > 600) throw RequestValidationException.For("durationMinutes", "The time allowed must be between 1 and 600 minutes.");
        AdmissionPaper p;
        if (id is { } pid) p = await PaperAsync(pid, ct);
        else db.AdmissionPapers.Add(p = new AdmissionPaper());
        p.Title = Text.Required(r.Title, "title", 200);
        p.Instructions = Text.Optional(r.Instructions, "instructions", 10_000);
        (p.GradeLevelId, p.CurriculumId, p.DurationMinutes) = (r.GradeLevelId, r.CurriculumId, r.DurationMinutes);
        audit.Record(id is null ? "admission_paper.created" : "admission_paper.updated", "AdmissionPaper", p.Id, p.Title);
        await db.SaveChangesAsync(ct);
        return p.Id;
    }

    /// <summary>A paper nobody was sent is removed with its questions; one that was sent is retired (its tests keep their questions).</summary>
    public async Task DeletePaperAsync(Guid id, CancellationToken ct)
    {
        var p = await PaperAsync(id, ct);
        // A paper that came with the software is retired too, so it is not added again.
        if (p.BuiltInKey is not null || await db.Exams.AnyAsync(e => e.AdmissionPaperId == id, ct)) p.IsArchived = true;
        else
        {
            var questionIds = p.Questions.Select(q => q.QuestionId).ToList();
            db.AdmissionPaperQuestions.RemoveRange(p.Questions);
            db.Questions.RemoveRange(await db.Questions.Where(q => questionIds.Contains(q.Id) && q.AdmissionOnly && !db.ExamQuestions.Any(x => x.QuestionId == q.Id)).ToListAsync(ct));
            db.AdmissionPapers.Remove(p);
        }
        audit.Record("admission_paper.deleted", "AdmissionPaper", p.Id, p.Title);
        await db.SaveChangesAsync(ct);
    }

    // ---------------- Questions ----------------

    /// <summary>Reads typed, pasted or uploaded question text. Nothing is saved: the admin checks it and marks the answers first.</summary>
    public IReadOnlyList<ReadSectionDto> Read(ReadQuestionsRequest r)
    {
        EnsureAdmin();
        if ((r.Text ?? "").Length > QuestionText.MaxChars) throw RequestValidationException.For("text", "That is too much text at once. Add the questions a subject at a time.");
        return QuestionText.Parse(r.Text).Select(s => new ReadSectionDto(s.Heading, s.Questions.Select(q => new ReadQuestionDto(q.Stem, q.Options, q.Correct)).ToList())).ToList();
    }

    public async Task AddQuestionsAsync(Guid paperId, AddAdmissionQuestionsRequest r, CancellationToken ct)
    {
        var p = await PaperAsync(paperId, ct);
        if (r.Questions is not { Count: > 0 }) throw RequestValidationException.For("questions", "Add at least one question.");
        if (p.Questions.Count + r.Questions.Count > MaxQuestionsPerPaper) throw RequestValidationException.For("questions", $"A paper holds at most {MaxQuestionsPerPaper} questions.");
        var subjectIds = r.Questions.Select(q => q.SubjectId).Distinct().ToList();
        if (await db.Subjects.CountAsync(s => subjectIds.Contains(s.Id), ct) != subjectIds.Count) throw RequestValidationException.For("subjectId", "Choose a subject for every question.");
        var order = p.Questions.Count == 0 ? 0 : p.Questions.Max(q => q.SortOrder) + 1;
        var n = 0;
        foreach (var q in r.Questions)
        {
            n++;
            var question = new Question { SubjectId = q.SubjectId, AdmissionOnly = true };
            Fill(question, q, $"Question {n}");
            db.Questions.Add(question);
            p.Questions.Add(new AdmissionPaperQuestion { QuestionId = question.Id, Question = question, SortOrder = order++, Marks = question.DefaultMarks });
        }
        audit.Record("admission_paper.questions_added", "AdmissionPaper", p.Id, $"{p.Title}: {r.Questions.Count}");
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Changes one question of a paper. A question that already went out in a sent test is left as those students saw
    /// it: the paper gets a new question in its place.
    /// </summary>
    public async Task UpdateQuestionAsync(Guid paperId, Guid paperQuestionId, NewAdmissionQuestion r, CancellationToken ct)
    {
        var p = await PaperAsync(paperId, ct);
        var pq = p.Questions.FirstOrDefault(q => q.Id == paperQuestionId) ?? throw new NotFoundException("Question");
        if (!await db.Subjects.AnyAsync(s => s.Id == r.SubjectId, ct)) throw RequestValidationException.For("subjectId", "Choose a subject.");
        var question = await db.Questions.Include(q => q.Options).FirstAsync(q => q.Id == pq.QuestionId, ct);
        if (await db.ExamQuestions.AnyAsync(x => x.QuestionId == question.Id, ct))
        {
            question = new Question { AdmissionOnly = true };
            db.Questions.Add(question);
            pq.QuestionId = question.Id;
            pq.Question = question;
        }
        else db.QuestionOptions.RemoveRange(question.Options);
        question.SubjectId = r.SubjectId;
        Fill(question, r, "The question");
        pq.Marks = question.DefaultMarks;
        audit.Record("admission_paper.question_updated", "AdmissionPaper", p.Id, p.Title);
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveQuestionAsync(Guid paperId, Guid paperQuestionId, CancellationToken ct)
    {
        var p = await PaperAsync(paperId, ct);
        var pq = p.Questions.FirstOrDefault(q => q.Id == paperQuestionId) ?? throw new NotFoundException("Question");
        db.AdmissionPaperQuestions.Remove(pq);
        // The question itself goes too, unless a sent test still shows it.
        var question = await db.Questions.FirstAsync(q => q.Id == pq.QuestionId, ct);
        if (!await db.ExamQuestions.AnyAsync(x => x.QuestionId == question.Id, ct)) db.Questions.Remove(question);
        audit.Record("admission_paper.question_removed", "AdmissionPaper", p.Id, p.Title);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Checks one question and writes it: two to eight options, at least one marked right, nothing empty.</summary>
    private static void Fill(Question question, NewAdmissionQuestion r, string name)
    {
        var options = (r.Options ?? []).Select(o => (o ?? "").Trim()).ToList();
        if (options.Count is < 2 or > QuestionText.MaxOptions) throw RequestValidationException.For("questions", $"{name} needs between 2 and {QuestionText.MaxOptions} options.");
        if (options.Any(o => o.Length is 0 or > 500)) throw RequestValidationException.For("questions", $"{name} has an empty option, or one longer than 500 characters.");
        var correct = (r.Correct ?? []).Distinct().ToList();
        if (correct.Count == 0) throw RequestValidationException.For("questions", $"{name} has no right answer marked. Mark the right answer of every question.");
        if (correct.Any(i => i < 0 || i >= options.Count)) throw RequestValidationException.For("questions", $"{name}: the marked answer is not one of its options.");
        if (correct.Count == options.Count) throw RequestValidationException.For("questions", $"{name}: every option is marked right. Leave at least one wrong.");
        if (r.Marks is <= 0 or > 100) throw RequestValidationException.For("questions", $"{name}: marks must be between 0 and 100.");
        question.Stem = Text.Required(r.Stem, "questions", 2000);
        question.DefaultMarks = r.Marks;
        question.Type = TypeFor(options, correct.Count);
        question.Options = options.Select((o, i) => new QuestionOption { Text = o, IsCorrect = correct.Contains(i), SortOrder = i }).ToList();
        question.Validate();
    }

    private static QuestionType TypeFor(IReadOnlyCollection<string> options, int right) =>
        right > 1 ? QuestionType.MultipleChoice
        : options.Count == 2 && options.Any(o => o.Equals("True", StringComparison.OrdinalIgnoreCase)) && options.Any(o => o.Equals("False", StringComparison.OrdinalIgnoreCase)) ? QuestionType.TrueFalse
        : QuestionType.SingleChoice;

    /// <summary>
    /// Ticks the right answers of questions that have none yet (a list that arrived without a key), several at once.
    /// A question that already has its answer is changed with <see cref="UpdateQuestionAsync"/>, not here.
    /// </summary>
    public async Task MarkAnswersAsync(Guid paperId, MarkAdmissionAnswersRequest r, CancellationToken ct)
    {
        var p = await PaperAsync(paperId, ct);
        if (r.Answers is not { Count: > 0 }) throw RequestValidationException.For("answers", "Tick the right answer of at least one question.");
        var ids = p.Questions.ToDictionary(q => q.Id, q => q.QuestionId);
        var wanted = r.Answers.Select(a => a.QuestionId).Distinct().ToList();
        if (wanted.Count != r.Answers.Count || wanted.Any(id => !ids.ContainsKey(id))) throw new NotFoundException("Question");
        var questionIds = wanted.Select(id => ids[id]).ToList();
        var questions = await db.Questions.Include(q => q.Options).Where(q => questionIds.Contains(q.Id)).ToDictionaryAsync(q => q.Id, ct);
        foreach (var a in r.Answers)
        {
            var question = questions[ids[a.QuestionId]];
            if (question.Options.Any(o => o.IsCorrect)) throw new ConflictException("That question already has its right answer. Use the pencil to change it.", "already_marked");
            var options = question.Options.OrderBy(o => o.SortOrder).ToList();
            var right = (a.Correct ?? []).Distinct().ToList();
            if (right.Count == 0 || right.Any(i => i < 0 || i >= options.Count)) throw RequestValidationException.For("answers", "Tick one of the question's own options.");
            if (right.Count == options.Count) throw RequestValidationException.For("answers", "Every option is ticked. Leave at least one wrong.");
            for (var i = 0; i < options.Count; i++) options[i].IsCorrect = right.Contains(i);
            question.Type = TypeFor(options.Select(o => o.Text).ToList(), right.Count);
            question.Validate();
        }
        audit.Record("admission_paper.answers_marked", "AdmissionPaper", p.Id, $"{p.Title}: {r.Answers.Count}");
        await db.SaveChangesAsync(ct);
    }

    // ---------------- Sending ----------------

    /// <summary>Newly admitted students who have not been sent the test, newest first: the list the admin sends from.</summary>
    public async Task<IReadOnlyList<AdmissionCandidateDto>> CandidatesAsync(Guid? gradeLevelId, CancellationToken ct)
    {
        EnsureAdmin();
        var since = clock.UtcNow.AddDays(-NewAdmissionDays);
        var q = db.Students.Where(s => s.Status != PersonStatus.Archived && s.CreatedAtUtc >= since
            && !db.ExamRecipients.Any(r => r.StudentId == s.Id && db.Exams.Any(e => e.Id == r.ExamId && e.Purpose == ExamPurpose.Admission)));
        // A student whose class is not recorded yet is offered for every paper; the admin knows which one fits.
        if (gradeLevelId is { } g) q = q.Where(s => s.GradeLevelId == g || s.GradeLevelId == null);
        return await q.OrderByDescending(s => s.CreatedAtUtc).Take(200)
            .Select(s => new AdmissionCandidateDto(s.Id, s.User!.FullName, s.StudentCode, s.GradeLevelId,
                db.GradeLevels.Where(x => x.Id == s.GradeLevelId).Select(x => x.Name).FirstOrDefault(), s.CreatedAtUtc))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Sends the paper to one newly admitted student: once per student, and only while the admission is new. The
    /// questions are copied, the test waits until <paramref name="r"/>'s last day, and the student and their parents are told.
    /// </summary>
    public async Task<Guid> SendAsync(Guid paperId, SendAdmissionTestRequest r, CancellationToken ct)
    {
        var p = await PaperAsync(paperId, ct);
        if (p.Questions.Count == 0) throw new DomainException("Add the questions before sending this paper.", "no_questions");
        var unmarked = await db.AdmissionPaperQuestions.CountAsync(q => q.PaperId == p.Id && !q.Question!.Options.Any(o => o.IsCorrect), ct);
        if (unmarked > 0) throw new DomainException($"{unmarked} question{(unmarked == 1 ? " has" : "s have")} no right answer yet. Tick the right answer of every question before sending.", "answers_missing");
        var student = await db.Students.Where(s => s.Id == r.StudentId && s.Status != PersonStatus.Archived)
            .Select(s => new { s.Id, s.GradeLevelId, s.CreatedAtUtc, s.User!.FullName }).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Student");
        var now = clock.UtcNow;
        if (student.CreatedAtUtc < now.AddDays(-NewAdmissionDays))
            throw new DomainException($"The admission test is for newly admitted students (within {NewAdmissionDays} days of admission).", "not_new_admission");
        if (student.GradeLevelId is { } grade && grade != p.GradeLevelId)
            throw new DomainException("This paper is for another class than the student's. Choose the paper of the student's class.", "other_class");
        if (await Tests.AnyAsync(e => e.Recipients.Any(x => x.StudentId == student.Id), ct))
            throw new ConflictException("This student was already sent an admission test.", "already_sent");
        var closes = r.LastDayUtc is { } last ? DateTime.SpecifyKind(last, DateTimeKind.Utc) : now.AddDays(DefaultOpenDays);
        if (closes <= now.AddMinutes(p.DurationMinutes)) throw RequestValidationException.For("lastDayUtc", "The last day must leave time to take the test.");
        if (closes > now.AddDays(MaxOpenDays)) throw RequestValidationException.For("lastDayUtc", $"The test can wait at most {MaxOpenDays} days.");

        var questions = await db.AdmissionPaperQuestions.Where(q => q.PaperId == p.Id).OrderBy(q => q.SortOrder)
            .Select(q => new { q.QuestionId, q.Marks, q.Question!.SubjectId }).ToListAsync(ct);
        var exam = new Exam
        {
            Title = p.Title, Instructions = p.Instructions, Purpose = ExamPurpose.Admission, AdmissionPaperId = p.Id,
            TeacherId = null, SubjectId = questions[0].SubjectId, GradeLevelId = p.GradeLevelId, CurriculumId = p.CurriculumId,
            OpensAtUtc = now, ClosesAtUtc = closes, DurationMinutes = p.DurationMinutes, MaxAttempts = 1,
            // Marked at once: the result opens to the student and the family as soon as the test is handed in.
            Status = ExamStatus.Published, ResultsReleased = true,
        };
        var order = 0;
        foreach (var q in questions) exam.Questions.Add(new ExamQuestion { QuestionId = q.QuestionId, Marks = q.Marks, SortOrder = order++ });
        exam.Recipients.Add(new ExamRecipient { StudentId = student.Id });
        db.Exams.Add(exam);
        audit.Record("admission_test.sent", "Student", student.Id, $"{student.FullName} · {p.Title}");
        await notify.NotifyAsync([student.Id], NotificationType.ExamPublished, "Attend your admission test",
            $"{p.Title}: {questions.Count} questions, {p.DurationMinutes} minutes. Take it by {closes:u}.", "/admission-test", $"admission-test:{exam.Id}", ct);
        var parents = (await notify.WithGuardiansAsync([student.Id], ct)).Where(x => x != student.Id);
        await notify.NotifyAsync(parents, NotificationType.ExamPublished, $"{Automation.Fmt.FirstName(student.FullName)} has an admission test",
            $"{p.Title}: {questions.Count} questions, {p.DurationMinutes} minutes, from their own account. To take by {closes:u}.",
            $"/parent/admission-test/{student.Id}", $"admission-test:{exam.Id}", ct);
        await db.SaveChangesAsync(ct);
        return exam.Id;
    }

    /// <summary>Takes back a test the student has not started (sent by mistake, or the wrong paper). A started test is a result and stays.</summary>
    public async Task WithdrawAsync(Guid examId, CancellationToken ct)
    {
        EnsureAdmin();
        var e = await Tests.Include(x => x.Questions).Include(x => x.Recipients).FirstOrDefaultAsync(x => x.Id == examId, ct) ?? throw new NotFoundException("Admission test");
        if (await db.ExamAttempts.AnyAsync(a => a.ExamId == e.Id, ct))
            throw new DomainException("The student has already started this test, so it is kept.", "test_started");
        var studentId = e.Recipients.Select(x => x.StudentId).FirstOrDefault();
        db.ExamQuestions.RemoveRange(e.Questions);
        db.ExamRecipients.RemoveRange(e.Recipients);
        db.Exams.Remove(e);
        audit.Record("admission_test.withdrawn", "Student", studentId, e.Title);
        await db.SaveChangesAsync(ct);
    }

    // ---------------- Reading a test ----------------

    /// <summary>Every sent test, newest first (admins): who, which paper, where it stands, the marks.</summary>
    public async Task<IReadOnlyList<AdmissionTestDto>> SentAsync(CancellationToken ct)
    {
        EnsureAdmin();
        var list = await Tests.Where(e => e.Recipients.Any(r => db.Students.Any(s => s.Id == r.StudentId && s.Status != PersonStatus.Archived)))
            .OrderByDescending(e => e.OpensAtUtc).Take(300).ToListAsync(ct);
        var result = new List<AdmissionTestDto>();
        foreach (var e in list) result.Add(await DescribeAsync(e, detail: false, ct));
        return result;
    }

    /// <summary>The admission test of one student, for an admin or a linked parent: marks by subject and every answer once it is done.</summary>
    public async Task<AdmissionTestDto?> ForStudentAsync(Guid studentId, CancellationToken ct)
    {
        if (!access.IsAdmin && !(access.IsParent && (await access.ChildIdsAsync(ct)).Contains(studentId))) throw new NotFoundException("Student");
        if (!await db.Students.AnyAsync(s => s.Id == studentId && (access.IsAdmin || s.Status != PersonStatus.Archived), ct)) throw new NotFoundException("Student");
        var e = await Tests.Where(x => x.Recipients.Any(r => r.StudentId == studentId)).OrderByDescending(x => x.OpensAtUtc).FirstOrDefaultAsync(ct);
        return e is null ? null : await DescribeAsync(e, detail: true, ct);
    }

    /// <summary>The signed-in student's own admission test, if they were sent one. A test whose time ran out is handed in here.</summary>
    public async Task<AdmissionTestDto?> MineAsync(CancellationToken ct)
    {
        access.Require(Permissions.ExamsTake);
        var e = await Tests.Where(x => x.Recipients.Any(r => r.StudentId == user.UserId)).OrderByDescending(x => x.OpensAtUtc).FirstOrDefaultAsync(ct);
        if (e is null) return null;
        var open = await db.ExamAttempts.Where(a => a.ExamId == e.Id && a.StudentId == user.UserId && a.Status == AttemptStatus.InProgress).FirstOrDefaultAsync(ct);
        if (open is not null && open.IsExpired(clock.UtcNow)) await exams.SubmitAsync(open.Id, ct);
        return await DescribeAsync(e, detail: true, ct);
    }

    private async Task<AdmissionTestDto> DescribeAsync(Exam e, bool detail, CancellationToken ct)
    {
        var student = await db.ExamRecipients.Where(r => r.ExamId == e.Id)
            .Select(r => new { r.StudentId, Name = db.Users.Where(u => u.Id == r.StudentId).Select(u => u.FullName).First() }).FirstAsync(ct);
        var attempt = await db.ExamAttempts.Where(a => a.ExamId == e.Id && a.StudentId == student.StudentId).OrderByDescending(a => a.AttemptNumber)
            .Select(a => new { a.Id, a.Status, a.DeadlineUtc, a.SubmittedAtUtc, a.Score }).FirstOrDefaultAsync(ct);
        var now = clock.UtcNow;
        var state = attempt is null ? (now >= e.ClosesAtUtc ? AdmissionTestState.Missed : AdmissionTestState.Waiting)
            : attempt.Status == AttemptStatus.InProgress ? AdmissionTestState.InProgress : AdmissionTestState.Done;
        var totals = await db.ExamQuestions.Where(q => q.ExamId == e.Id).GroupBy(_ => 1).Select(g => new { Count = g.Count(), Marks = g.Sum(q => q.Marks) }).FirstAsync(ct);
        var done = state == AdmissionTestState.Done && attempt is not null;

        IReadOnlyList<AdmissionSubjectScoreDto> subjects = [];
        IReadOnlyList<AnswerResultDto> answers = [];
        if (done)
        {
            var rows = await db.ExamAnswers.Where(a => a.AttemptId == attempt!.Id)
                .Join(db.ExamQuestions, a => a.ExamQuestionId, q => q.Id, (a, q) => new { q.SortOrder, q.Marks, a.IsCorrect, a.AwardedMarks, q.Question!.SubjectId })
                .ToListAsync(ct);
            var names = await db.Subjects.Where(s => rows.Select(x => x.SubjectId).Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
            // Subjects in the order of the paper.
            subjects = rows.GroupBy(x => x.SubjectId).OrderBy(g => g.Min(x => x.SortOrder))
                .Select(g => new AdmissionSubjectScoreDto(names.GetValueOrDefault(g.Key, "Subject"), g.Count(), g.Count(x => x.IsCorrect == true), g.Sum(x => x.AwardedMarks ?? 0), g.Sum(x => x.Marks))).ToList();
            if (detail) answers = (await exams.ResultAsync(attempt!.Id, ct)).Answers;
        }
        return new AdmissionTestDto(e.Id, student.StudentId, student.Name, e.Title, e.Instructions, state, e.OpensAtUtc, e.ClosesAtUtc, e.DurationMinutes,
            totals.Count, totals.Marks, attempt?.Id, state == AdmissionTestState.InProgress ? attempt!.DeadlineUtc : null, attempt?.SubmittedAtUtc,
            done ? attempt!.Score : null, subjects, answers,
            await db.GradeLevels.Where(g => g.Id == e.GradeLevelId).Select(g => g.Name).FirstOrDefaultAsync(ct));
    }
}
