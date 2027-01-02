using StudentSync.Domain.Assessments;

namespace StudentSync.Contracts;

// ---- Admission tests (owner request 2027-01-02): a paper per class, sent once to each newly admitted student ----

/// <summary>
/// A paper in the admin's list. <paramref name="Ready"/>: it has questions and each has its right answer, so it can be
/// sent. <paramref name="Unmarked"/>: questions still waiting for the admin to tick the right answer.
/// </summary>
public sealed record AdmissionPaperDto(Guid Id, string Title, Guid GradeLevelId, string GradeName, Guid? CurriculumId, string? CurriculumName, int DurationMinutes,
    int QuestionCount, decimal TotalMarks, int Sent, int Taken, bool Ready, int Unmarked = 0);

public sealed record AdmissionPaperDetailDto(Guid Id, string Title, string? Instructions, Guid GradeLevelId, string GradeName, Guid? CurriculumId, int DurationMinutes,
    IReadOnlyList<AdmissionQuestionDto> Questions, decimal TotalMarks, int Sent);

/// <summary>One question of a paper, with its key (admins only).</summary>
public sealed record AdmissionQuestionDto(Guid Id, Guid SubjectId, string SubjectName, string Stem, IReadOnlyList<AdmissionOptionDto> Options, decimal Marks, int SortOrder);
public sealed record AdmissionOptionDto(string Text, bool IsCorrect);

public sealed record SaveAdmissionPaperRequest(string Title, Guid GradeLevelId, Guid? CurriculumId, string? Instructions, int DurationMinutes);

/// <summary>Typed or pasted question text, or the words of an uploaded text file.</summary>
public sealed record ReadQuestionsRequest(string Text);
public sealed record ReadSectionDto(string Heading, IReadOnlyList<ReadQuestionDto> Questions);
/// <summary><paramref name="Correct"/>: positions of the options the text itself marked right (often none: the admin marks them).</summary>
public sealed record ReadQuestionDto(string Stem, IReadOnlyList<string> Options, IReadOnlyList<int> Correct);

/// <summary>Questions to add to a paper, each with its subject and the options the admin marked right (at least one).</summary>
public sealed record AddAdmissionQuestionsRequest(List<NewAdmissionQuestion> Questions);
public sealed record NewAdmissionQuestion(Guid SubjectId, string Stem, List<string> Options, List<int> Correct, decimal Marks = 1);

/// <summary>The right answers of questions that have none yet: positions of the right options, per question of the paper.</summary>
public sealed record MarkAdmissionAnswersRequest(List<AdmissionAnswerMark> Answers);
public sealed record AdmissionAnswerMark(Guid QuestionId, List<int> Correct);

/// <summary><paramref name="LastDayUtc"/>: the moment the test can no longer be started (default: a week from sending).</summary>
public sealed record SendAdmissionTestRequest(Guid StudentId, DateTime? LastDayUtc);

public enum AdmissionTestState { Waiting, InProgress, Done, Missed }

/// <summary>
/// A student's admission test as its readers see it: the student, their parents and admins. Marks appear only once it
/// is <see cref="AdmissionTestState.Done"/>; <paramref name="Subjects"/> and <paramref name="Answers"/> are empty before.
/// </summary>
public sealed record AdmissionTestDto(Guid ExamId, Guid StudentId, string StudentName, string Title, string? Instructions, AdmissionTestState State,
    DateTime SentAtUtc, DateTime ClosesAtUtc, int DurationMinutes, int QuestionCount, decimal TotalMarks, Guid? AttemptId, DateTime? DeadlineUtc,
    DateTime? SubmittedAtUtc, decimal? Score, IReadOnlyList<AdmissionSubjectScoreDto> Subjects, IReadOnlyList<AnswerResultDto> Answers, string? GradeName = null);

public sealed record AdmissionSubjectScoreDto(string Subject, int Questions, int Correct, decimal Marks, decimal TotalMarks);

/// <summary>A newly admitted student who has not been sent the test yet.</summary>
public sealed record AdmissionCandidateDto(Guid Id, string FullName, string StudentCode, Guid? GradeLevelId, string? GradeName, DateTime AdmittedAtUtc);

/// <summary>The answer to "is there an admission test?": <paramref name="Test"/> is null when none was sent.</summary>
public sealed record AdmissionTestAnswer(AdmissionTestDto? Test);
