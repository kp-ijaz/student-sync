using StudentSync.Domain.Content;
using StudentSync.Domain.People;

namespace StudentSync.Contracts;

// ---------- The parent's home ----------

/// <summary>What a parent sees: their children, and one child's week. Read-only, and only for a verified child.</summary>
public sealed record FamilyHomeDto(IReadOnlyList<LookupItem> Children, FamilyChildDto? Child);

public sealed record FamilyChildDto(
    Guid StudentId, string Name, string? GradeName, FamilyMentorDto? Mentor,
    IReadOnlyList<FamilyClassDto> NextClasses,
    FamilyMoneyDto Money,
    FamilyAttendanceDto Attendance,
    IReadOnlyList<FamilyClassReportDto> ClassReports,
    IReadOnlyList<ChapterProgressDto> Chapters,
    IReadOnlyList<ProgressReportDto> MonthlyReports,
    IReadOnlyList<ExamResultItemDto> Results,
    IReadOnlyList<FamilyTeacherDto> Teachers,
    IReadOnlyList<FamilyRequestDto> Requests);

/// <summary>A class to come. No joining link: the class is the student's to join.</summary>
public sealed record FamilyClassDto(Guid SessionId, string Title, string? SubjectName, string TeacherName, DateTime StartUtc, DateTime EndUtc);

/// <summary>Hours left of what was bought, and what is still to pay. No prices, payments or packages.</summary>
public sealed record FamilyMoneyDto(string CurrencyCode, bool HasPackage, decimal HoursLeft, decimal Due, DateOnly? DueOn);

/// <summary>This month at the centre's calendar, and the latest classes marked.</summary>
public sealed record FamilyAttendanceDto(int AttendedThisMonth, int MissedThisMonth, IReadOnlyList<FamilyAttendanceItemDto> Recent);
public sealed record FamilyAttendanceItemDto(Guid SessionId, string ClassTitle, DateTime StartUtc, Domain.Scheduling.AttendanceStatus Status);

public sealed record FamilyClassReportDto(
    Guid SessionId, DateTime StartUtc, string? SubjectName, string? ChapterTitle, string TeacherName, string Covered, string? Homework, string? NextSteps,
    ClassUnderstanding? Understanding, int? QuickCheckScore, int? QuickCheckOutOf);

public sealed record FamilyMentorDto(Guid TeacherId, string Name, string? PhotoUrl);

/// <summary>A teacher of the student, and this month's rating by the reader if they gave one.</summary>
public sealed record FamilyTeacherDto(Guid TeacherId, string Name, string? PhotoUrl, string? Subjects, int? MyRating, string? MyComment);

/// <summary>
/// One syllabus chapter a student has worked on, from the shared class reports that name it: how many classes, when
/// last, how the latest went and the quick-check answers added up. Nothing here is a percentage of the syllabus.
/// </summary>
public sealed record ChapterProgressDto(
    Guid ChapterId, string SubjectName, string ChapterTitle, int Classes, DateOnly LastClassOn, ClassUnderstanding? LatestUnderstanding,
    int? QuickCheckRight, int? QuickCheckAsked);

// ---------- Rating a teacher, asking the centre ----------

/// <summary><c>StudentId</c>: the child (a parent); left out by a student, who rates their own teacher.</summary>
public sealed record RateTeacherRequest(Guid TeacherId, int Rating, string? Comment = null, Guid? StudentId = null);

public sealed record AskFamilyRequest(FamilyRequestKind Kind, Guid TeacherId, string Note, string? PreferredTime = null, Guid? StudentId = null);

public sealed record FamilyRequestDto(
    Guid Id, FamilyRequestKind Kind, Guid StudentId, string StudentName, string? StudentCode, Guid TeacherId, string TeacherName, string AskedBy, bool AskedByParent,
    string Note, string? PreferredTime, FamilyRequestStatus Status, string? Answer, DateTime? MeetingAtUtc, DateTime CreatedAtUtc, DateTime? AnsweredAtUtc, string RowVersion);

/// <summary><c>MeetingAtUtc</c>: required when a meeting is accepted.</summary>
public sealed record AnswerFamilyRequest(bool Accept, string? Answer, DateTime? MeetingAtUtc, string? RowVersion);

/// <summary>A student's page of their teachers: rate them, ask for a change, see what was answered.</summary>
public sealed record MyTeachersDto(FamilyMentorDto? Mentor, IReadOnlyList<FamilyTeacherDto> Teachers, IReadOnlyList<FamilyRequestDto> Requests);

/// <summary>Ratings for the admin: each teacher's average, and what was written.</summary>
public sealed record TeacherFeedbackSummaryDto(IReadOnlyList<TeacherRatingDto> Teachers, IReadOnlyList<TeacherFeedbackItemDto> Latest);
public sealed record TeacherRatingDto(Guid TeacherId, string TeacherName, decimal Average, int Ratings, int ThisMonth);
public sealed record TeacherFeedbackItemDto(Guid Id, Guid TeacherId, string TeacherName, Guid StudentId, string StudentName, string By, bool ByParent, DateOnly Month, int Rating, string? Comment, DateTime AtUtc);

// ---------- Parent accounts (admin) ----------

/// <summary>A parent's sign-in. <c>IsActive</c> false = switched off (cannot sign in).</summary>
public sealed record ParentAccountDto(Guid Id, string FullName, string Email, bool IsActive, DateTime? LastLoginAtUtc, IReadOnlyList<ChildLinkDto> Children);

/// <summary>Creates a parent's sign-in and, when <c>StudentId</c> is given, links that child in the same step.</summary>
public sealed record CreateParentAccountRequest(string FullName, string Email, Guid? StudentId = null, GuardianRelationship Relationship = GuardianRelationship.Guardian);
public sealed record UpdateParentRequest(string FullName, bool IsActive);
public sealed record SetMentorRequest(Guid? TeacherId);
