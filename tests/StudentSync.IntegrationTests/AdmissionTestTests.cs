using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudentSync.Application.Assessments;
using StudentSync.Contracts;
using StudentSync.Domain.Assessments;
using StudentSync.Domain.People;
using StudentSync.Infrastructure.Persistence;

namespace StudentSync.IntegrationTests;

/// <summary>
/// The admission test (owner request 2027-01-02): the admin keeps a paper per class, adds or uploads its questions and
/// marks every right answer, and sends it once to a newly admitted student. The student answers against the server's
/// clock; the test is marked the moment it is handed in, and the marks and every answer are open to the student, their
/// linked parents and the admins, and to nobody else.
/// </summary>
public sealed class AdmissionTestTests(ApiFixture api)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private const string Pasted = """
        Class 12
        Accountancy

        1. What is the minimum number of partners required to form a partnership firm?
           A. One
           B. Two
           C. Five
           D. Three

        2. A partnership firm must have at least 2 partners
           A. True
           B. False
        Economics – Class 12

        1. Which of the following are factors of production?
           A. Labour
           B. Consumer demand
           C. Capital
           D. Land
        """;

    private sealed record World(Client Admin, Guid Grade, Guid Paper, Guid Accountancy, Guid Economics, string Tag);

    private async Task<Client> FirstSignIn(string email, string temporary, string tag)
    {
        var first = await api.LoginAsync(email, temporary);
        await first.Post("me/password", new ChangePasswordRequest(temporary, $"Admit-{tag}-Pw1"));
        return await api.LoginAsync(email, $"Admit-{tag}-Pw1");
    }

    private async Task<(Client Client, Guid Id)> Student(World w, string name, Guid? grade)
    {
        var email = $"{name.ToLowerInvariant()}-{w.Tag}@horizon.example.test";
        var created = await w.Admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"{name} {w.Tag} (Demo Student)", email, $"{name[..2].ToUpperInvariant()}-{w.Tag}", grade, null, "Asia/Dubai"));
        return (await FirstSignIn(email, created.TemporaryPassword, w.Tag), created.Id);
    }

    /// <summary>A class, two subjects and a paper with three questions (2 marks in Accountancy, 1 in Economics), read from pasted text.</summary>
    private async Task<World> SetUp()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var tag = Tag();
        var grade = (await admin.Post<IdResponse>("academics/grades", new SaveGradeLevelRequest($"Class 12 {tag}", 120))).Id;
        var accountancy = (await admin.Post<IdResponse>("academics/centre-subjects", new CentreSubjectRequest($"Accountancy {tag}"))).Id;
        var economics = (await admin.Post<IdResponse>("academics/centre-subjects", new CentreSubjectRequest($"Economics {tag}"))).Id;
        var paper = (await admin.Post<IdResponse>("admission-tests/papers", new SaveAdmissionPaperRequest($"Admission test {tag}", grade, null, "Read each question. One answer unless it says otherwise.", 20))).Id;

        var read = await admin.Post<List<ReadSectionDto>>("admission-tests/read", new ReadQuestionsRequest(Pasted));
        Assert.Equal(["Class 12 · Accountancy", "Economics – Class 12"], read.Select(s => s.Heading));
        Assert.Equal([2, 1], read.Select(s => s.Questions.Count));
        Assert.All(read.SelectMany(s => s.Questions), q => Assert.Empty(q.Correct)); // no answer is guessed

        // The admin marks the right answers: B; True; Labour, Capital and Land.
        var a = read[0].Questions;
        var e = read[1].Questions;
        await admin.Post($"admission-tests/papers/{paper}/questions", new AddAdmissionQuestionsRequest(
        [
            new NewAdmissionQuestion(accountancy, a[0].Stem, [.. a[0].Options], [1]),
            new NewAdmissionQuestion(accountancy, a[1].Stem, [.. a[1].Options], [0]),
            new NewAdmissionQuestion(economics, e[0].Stem, [.. e[0].Options], [0, 2, 3]),
        ]));
        return new World(admin, grade, paper, accountancy, economics, tag);
    }

    [Fact]
    public async Task A_new_student_takes_the_test_once_and_the_marks_are_there_at_once_for_the_family_and_the_admin()
    {
        var w = await SetUp();
        var (student, id) = await Student(w, "Newcomer", w.Grade);
        var (other, _) = await Student(w, "Bystander", w.Grade);
        var email = $"mum-{w.Tag}@horizon.example.test";
        var made = await w.Admin.Post<CreatedPersonResponse>("parents", new CreateParentAccountRequest($"Mum {w.Tag} (Demo Parent)", email, id, GuardianRelationship.Mother));
        var parent = await FirstSignIn(email, made.TemporaryPassword, w.Tag);

        Assert.Null((await student.Get<AdmissionTestAnswer>("admission-test/mine")).Test);
        Assert.Contains(await w.Admin.Get<List<AdmissionCandidateDto>>($"admission-tests/candidates?gradeLevelId={w.Grade}"), c => c.Id == id);
        var examId = (await w.Admin.Post<IdResponse>($"admission-tests/papers/{w.Paper}/send", new SendAdmissionTestRequest(id, null))).Id;
        Assert.DoesNotContain(await w.Admin.Get<List<AdmissionCandidateDto>>($"admission-tests/candidates?gradeLevelId={w.Grade}"), c => c.Id == id);
        // Once per student.
        Assert.Equal(HttpStatusCode.Conflict, (await w.Admin.PostRaw($"admission-tests/papers/{w.Paper}/send", new SendAdmissionTestRequest(id, null))).StatusCode);

        var waiting = (await student.Get<AdmissionTestAnswer>("admission-test/mine")).Test!;
        Assert.Equal(AdmissionTestState.Waiting, waiting.State);
        Assert.Equal((3, 3m, 20), (waiting.QuestionCount, waiting.TotalMarks, waiting.DurationMinutes));
        Assert.Null(waiting.Score);
        Assert.Empty(waiting.Answers);
        Assert.Null((await other.Get<AdmissionTestAnswer>("admission-test/mine")).Test);
        // It is not one of the ordinary exams.
        Assert.DoesNotContain(await student.Get<List<ExamListItemDto>>("exams"), x => x.Id == examId);

        // The server starts the clock; the questions arrive without the key.
        var attempt = await student.Post<AttemptDto>($"exams/{examId}/attempts", new { });
        Assert.InRange((attempt.DeadlineUtc - attempt.StartedAtUtc).TotalMinutes, 19.9, 20.1);
        Assert.Equal(AdmissionTestState.InProgress, (await student.Get<AdmissionTestAnswer>("admission-test/mine")).Test!.State);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostRaw($"exams/{examId}/attempts", new { })).StatusCode);

        // Right, wrong, and two of three (a choose-all question is right only when all are chosen).
        var q = attempt.Questions;
        await student.Put($"attempts/{attempt.AttemptId}/answers", new SaveAnswerRequest(q[0].ExamQuestionId, new ExamResponse([q[0].Options[1].Id])));
        await student.Put($"attempts/{attempt.AttemptId}/answers", new SaveAnswerRequest(q[1].ExamQuestionId, new ExamResponse([q[1].Options[1].Id])));
        await student.Put($"attempts/{attempt.AttemptId}/answers", new SaveAnswerRequest(q[2].ExamQuestionId, new ExamResponse([q[2].Options[0].Id, q[2].Options[2].Id, q[2].Options[3].Id])));
        var result = await student.Post<AttemptResultDto>($"attempts/{attempt.AttemptId}/submit", null);
        Assert.Equal(2m, result.Score); // marked at once
        Assert.Equal(3, result.Answers.Count);

        foreach (var reader in new[] { (await student.Get<AdmissionTestAnswer>("admission-test/mine")).Test!,
                                       (await parent.Get<AdmissionTestAnswer>($"family/children/{id}/admission-test")).Test!,
                                       (await w.Admin.Get<AdmissionTestAnswer>($"admission-tests/students/{id}")).Test! })
        {
            Assert.Equal(AdmissionTestState.Done, reader.State);
            Assert.Equal(2m, reader.Score);
            Assert.Equal([(1, 2), (1, 1)], reader.Subjects.Select(s => (s.Correct, s.Questions)));
            Assert.StartsWith("Accountancy", reader.Subjects[0].Subject);
            Assert.Equal(3, reader.Answers.Count);
            Assert.Equal("Two", reader.Answers[0].CorrectAnswer);
        }
        Assert.Contains(await w.Admin.Get<List<AdmissionTestDto>>("admission-tests/sent"), t => t.ExamId == examId && t.Score == 2m);

        // Nobody else: another student, another family, a teacher. And there is no second try.
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetRaw($"attempts/{attempt.AttemptId}/result")).StatusCode);
        var teacher = await api.LoginAsync(Accounts.Amira);
        Assert.Equal(HttpStatusCode.NotFound, (await teacher.GetRaw($"attempts/{attempt.AttemptId}/result")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.GetRaw($"admission-tests/students/{id}")).StatusCode);
        Assert.DoesNotContain(await teacher.Get<List<ExamListItemDto>>("exams"), x => x.Id == examId);
        Assert.NotEqual(HttpStatusCode.OK, (await student.PostRaw($"exams/{examId}/attempts", new { })).StatusCode);
        // The parents and the admins were told the marks.
        var told = await parent.Get<PagedResult<NotificationDto>>("notifications?pageSize=20");
        Assert.Contains(told.Items, n => n.Title.Contains("admission test: 2 of 3") && n.Link == $"/parent/admission-test/{id}");
        // A started test is kept.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.Admin.DeleteRaw($"admission-tests/sent/{examId}")).StatusCode);
    }

    [Fact]
    public async Task Papers_are_the_admins_and_their_questions_stay_out_of_the_question_bank()
    {
        var w = await SetUp();
        var paper = await w.Admin.Get<AdmissionPaperDetailDto>($"admission-tests/papers/{w.Paper}");
        Assert.Equal(3, paper.Questions.Count);
        Assert.Equal([false, true, false, false], paper.Questions[0].Options.Select(o => o.IsCorrect));
        Assert.Contains(await w.Admin.Get<List<AdmissionPaperDto>>("admission-tests/papers"), p => p.Id == w.Paper && p.QuestionCount == 3 && p.Ready);

        var teacher = await api.LoginAsync(Accounts.Amira);
        var (student, _) = await Student(w, "Curious", w.Grade);
        foreach (var who in new[] { teacher, student })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await who.GetRaw("admission-tests/papers")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await who.GetRaw($"admission-tests/papers/{w.Paper}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await who.PostRaw("admission-tests/read", new ReadQuestionsRequest("1. x\nA. y\nB. z"))).StatusCode);
        }
        var bank = await w.Admin.Get<PagedResult<QuestionDto>>($"questions?subjectId={w.Accountancy}&pageSize=50");
        Assert.Empty(bank.Items);

        // Every question needs its answer marked; a question can be changed and removed.
        var unmarked = await w.Admin.PostRaw($"admission-tests/papers/{w.Paper}/questions", new AddAdmissionQuestionsRequest([new NewAdmissionQuestion(w.Economics, "Which is a central bank?", ["RBI", "SBI"], [])]));
        Assert.Equal(HttpStatusCode.BadRequest, unmarked.StatusCode);
        await w.Admin.Put($"admission-tests/papers/{w.Paper}/questions/{paper.Questions[0].Id}", new NewAdmissionQuestion(w.Accountancy, "How many partners at least?", ["One", "Two", "Three"], [1], 2));
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.DeleteRaw($"admission-tests/papers/{w.Paper}/questions/{paper.Questions[2].Id}")).StatusCode);
        var after = await w.Admin.Get<AdmissionPaperDetailDto>($"admission-tests/papers/{w.Paper}");
        Assert.Equal((2, 3m, "How many partners at least?"), (after.Questions.Count, after.TotalMarks, after.Questions[0].Stem));
    }

    [Fact]
    public async Task The_test_is_for_new_admissions_of_the_papers_class_and_an_unstarted_one_can_be_taken_back()
    {
        var w = await SetUp();
        // Another class.
        var elsewhere = (await w.Admin.Post<IdResponse>("academics/grades", new SaveGradeLevelRequest($"Class 11 {w.Tag}", 110))).Id;
        var (_, otherClass) = await Student(w, "Eleventh", elsewhere);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.Admin.PostRaw($"admission-tests/papers/{w.Paper}/send", new SendAdmissionTestRequest(otherClass, null))).StatusCode);

        // Admitted long ago.
        var (_, old) = await Student(w, "Longtime", w.Grade);
        using (var scope = api.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Students.IgnoreQueryFilters().Where(s => s.Id == old).ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAtUtc, DateTime.UtcNow.AddDays(-AdmissionTestService.NewAdmissionDays - 1)));
        }
        var refused = await w.Admin.PostRaw($"admission-tests/papers/{w.Paper}/send", new SendAdmissionTestRequest(old, null));
        Assert.Equal("not_new_admission", await Client.Code(refused));
        Assert.DoesNotContain(await w.Admin.Get<List<AdmissionCandidateDto>>("admission-tests/candidates"), c => c.Id == old);

        // Sent by mistake: taken back before the student starts, then it can be sent again.
        var (student, id) = await Student(w, "Mistake", w.Grade);
        var examId = (await w.Admin.Post<IdResponse>($"admission-tests/papers/{w.Paper}/send", new SendAdmissionTestRequest(id, DateTime.UtcNow.AddDays(3)))).Id;
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.DeleteRaw($"admission-tests/sent/{examId}")).StatusCode);
        Assert.Null((await student.Get<AdmissionTestAnswer>("admission-test/mine")).Test);
        await w.Admin.Post<IdResponse>($"admission-tests/papers/{w.Paper}/send", new SendAdmissionTestRequest(id, null));
        // A last day that leaves no time, or lies months ahead, is refused.
        var (_, late) = await Student(w, "Lastday", w.Grade);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Admin.PostRaw($"admission-tests/papers/{w.Paper}/send", new SendAdmissionTestRequest(late, DateTime.UtcNow.AddMinutes(5)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Admin.PostRaw($"admission-tests/papers/{w.Paper}/send", new SendAdmissionTestRequest(late, DateTime.UtcNow.AddDays(90)))).StatusCode);

        // A sent paper is retired, not deleted: its tests keep their questions.
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.DeleteRaw($"admission-tests/papers/{w.Paper}")).StatusCode);
        Assert.DoesNotContain(await w.Admin.Get<List<AdmissionPaperDto>>("admission-tests/papers"), p => p.Id == w.Paper);
        Assert.Equal(3, (await student.Get<AdmissionTestAnswer>("admission-test/mine")).Test!.QuestionCount);
    }

    /// <summary>
    /// The centre's own question lists (Class 11 and Class 12) are in the software as papers without anybody uploading
    /// them: once, with no right answer filled in. The admin ticks the answers on the paper; until every question has
    /// one the paper cannot be sent.
    /// </summary>
    [Fact]
    public async Task The_centres_question_lists_arrive_as_papers_without_answers_and_wait_for_the_admin_to_tick_them()
    {
        var w = await SetUp();
        var papers = await w.Admin.Get<List<AdmissionPaperDto>>("admission-tests/papers");
        var eleven = Assert.Single(papers, p => p.Title == "Initial Assessment – Class 11");
        var twelve = Assert.Single(papers, p => p.Title == "Initial Assessment – Class 12");
        Assert.Equal(("Class 11", "Class 12"), (eleven.GradeName, twelve.GradeName));
        Assert.All(new[] { eleven, twelve }, p => { Assert.Equal(20, p.QuestionCount); Assert.Equal(20, p.DurationMinutes); Assert.False(p.Ready); });
        // Asking again adds nothing.
        Assert.Equal(papers.Count, (await w.Admin.Get<List<AdmissionPaperDto>>("admission-tests/papers")).Count);

        var paper = await w.Admin.Get<AdmissionPaperDetailDto>($"admission-tests/papers/{twelve.Id}");
        // Each part is filed under the class's subject of that name (for Computer Applications: the computer subject the class has).
        var parts = paper.Questions.Select(q => q.SubjectName).Distinct().ToList();
        Assert.Equal(["Accountancy", "Economics", "Business Studies"], parts.Where((_, i) => i != 2));
        Assert.Contains(parts[2], new[] { "Computer Applications", "Computer Science", "Informatics Practices" });
        Assert.Equal("What is the minimum number of partners required to form a partnership firm?", paper.Questions[0].Stem);
        // Nothing is guessed: whatever this test has not ticked yet has no right answer.
        var open = paper.Questions.Where(q => !q.Options.Any(o => o.IsCorrect)).ToList();
        Assert.Equal(twelve.Unmarked, open.Count);
        Assert.True(open.Count >= 18);

        // A paper with an answer missing cannot be sent.
        var (_, student) = await Student(w, "Starter", null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.Admin.PostRaw($"admission-tests/papers/{twelve.Id}/send", new SendAdmissionTestRequest(student, null))).StatusCode);

        // Ticking: not nothing, not every option, not a question of another paper, and only the admin.
        var first = open[0];
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Admin.PutRaw($"admission-tests/papers/{twelve.Id}/answers", new MarkAdmissionAnswersRequest([new(first.Id, [])]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Admin.PutRaw($"admission-tests/papers/{twelve.Id}/answers", new MarkAdmissionAnswersRequest([new(first.Id, [0, 1, 2, 3])]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Admin.PutRaw($"admission-tests/papers/{twelve.Id}/answers", new MarkAdmissionAnswersRequest([new(first.Id, [7])]))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Admin.PutRaw($"admission-tests/papers/{eleven.Id}/answers", new MarkAdmissionAnswersRequest([new(first.Id, [1])]))).StatusCode);
        var teacher = await api.LoginAsync(Accounts.Amira);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.PutRaw($"admission-tests/papers/{twelve.Id}/answers", new MarkAdmissionAnswersRequest([new(first.Id, [1])]))).StatusCode);

        await w.Admin.Put($"admission-tests/papers/{twelve.Id}/answers", new MarkAdmissionAnswersRequest([new(first.Id, [1])]));
        Assert.Equal(open.Count - 1, (await w.Admin.Get<List<AdmissionPaperDto>>("admission-tests/papers")).Single(p => p.Id == twelve.Id).Unmarked);
        // An answer already saved is changed with the question's own form, not ticked over.
        Assert.Equal(HttpStatusCode.Conflict, (await w.Admin.PutRaw($"admission-tests/papers/{twelve.Id}/answers", new MarkAdmissionAnswersRequest([new(first.Id, [2])]))).StatusCode);

        // With every answer ticked the paper is ready and goes out; the student's marks follow the admin's key.
        await w.Admin.Put($"admission-tests/papers/{twelve.Id}/answers", new MarkAdmissionAnswersRequest(open.Skip(1).Select(q => new AdmissionAnswerMark(q.Id, [1])).ToList()));
        Assert.True((await w.Admin.Get<List<AdmissionPaperDto>>("admission-tests/papers")).Single(p => p.Id == twelve.Id).Ready);
        await w.Admin.Post<IdResponse>($"admission-tests/papers/{twelve.Id}/send", new SendAdmissionTestRequest(student, null));

        // Deleting a paper that came with the software retires it: it is not added again.
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.DeleteRaw($"admission-tests/papers/{eleven.Id}")).StatusCode);
        Assert.DoesNotContain(await w.Admin.Get<List<AdmissionPaperDto>>("admission-tests/papers"), p => p.Title == "Initial Assessment – Class 11");
    }
}
