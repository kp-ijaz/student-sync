using StudentSync.Domain.Communication;
using StudentSync.Domain.Scheduling;

namespace StudentSync.Contracts;

// ---------- Messaging ----------

public sealed record ConversationDto(Guid Id, ConversationType Type, string Title, IReadOnlyList<LookupItem> Participants, string? LastMessagePreview, DateTime LastMessageAtUtc, int UnreadCount);
public sealed record MessageDto(Guid Id, Guid ConversationId, Guid SenderId, string SenderName, string Body, DateTime CreatedAtUtc, FileDto? Attachment, bool IsMine);
public sealed record StartConversationRequest(Guid RecipientUserId, string Body);
public sealed record SendMessageRequest(string Body, Guid? AttachmentFileId);
public sealed record ContactDto(Guid UserId, string FullName, string Role, string? Context);

public sealed record AnnouncementDto(Guid Id, string Title, string Body, AnnouncementAudience Audience, Guid? BatchId, string? BatchName, string AuthorName, DateTime PublishedAtUtc, Guid? AuthorUserId = null);
public sealed record UpdateAnnouncementRequest(string Title, string Body);
public sealed record CreateAnnouncementRequest(string Title, string Body, AnnouncementAudience Audience, Guid? BatchId);

// ---------- Notifications ----------

public sealed record NotificationDto(Guid Id, NotificationType Type, string Title, string Body, string? Link, DateTime CreatedAtUtc, bool IsRead);
public sealed record NotificationPreferencesDto(bool EmailEnabled, bool PushEnabled, TimeOnly? QuietHoursStart, TimeOnly? QuietHoursEnd, IReadOnlyList<NotificationType> MutedTypes, bool EmailProviderConfigured, bool PushProviderConfigured);
public sealed record UpdateNotificationPreferencesRequest(bool EmailEnabled, bool PushEnabled, TimeOnly? QuietHoursStart, TimeOnly? QuietHoursEnd, List<NotificationType> MutedTypes);
/// <summary>A browser or installed web app (platform "web"): Token is the push subscription's address, with its two keys.</summary>
public sealed record RegisterDeviceRequest(string Platform, string Token, string? P256dh = null, string? Auth = null);
public sealed record UnregisterDeviceRequest(string Token);
/// <summary>PublicKey: what a browser subscribes with; null while the server has no push key pair.</summary>
public sealed record PushSetupDto(string? PublicKey);
/// <summary>Devices = this person's devices the test message was accepted for.</summary>
public sealed record PushTestResult(int Devices);
/// <summary>One person who can sign in, and whether notifications reach a device of theirs. No device address is ever included.</summary>
public sealed record DeviceReachDto(Guid UserId, string Name, StudentSync.Domain.Identity.UserRole Role, int Devices, DateTime? DeviceLastSeenAtUtc, bool SwitchedOff, DateTime? LastLoginAtUtc)
{
    /// <summary>Notifications arrive on at least one device and the person has not switched them off.</summary>
    public bool Reached => Devices > 0 && !SwitchedOff;
}
public sealed record DeviceReachSummaryDto(int People, int Reached, IReadOnlyList<DeviceReachDto> Items);
public sealed record UnreadCountsDto(int Notifications, int Messages);

// ---------- Dashboards ----------

public sealed record StatDto(string Key, string Label, string Value, string? Hint = null);

public sealed record AdminDashboardDto(
    IReadOnlyList<StatDto> Stats,
    IReadOnlyList<SessionListItemDto> UpcomingSessions,
    AttendanceSummaryDto AttendanceLast30Days,
    IReadOnlyList<SessionTypeCountDto> SessionsByType,
    IReadOnlyList<AlertDto> Alerts,
    IReadOnlyList<ActivityDto> RecentActivity);

public sealed record TeacherDashboardDto(
    SessionListItemDto? NextSession,
    IReadOnlyList<SessionListItemDto> TodaySessions,
    IReadOnlyList<SessionListItemDto> UpcomingSessions,
    IReadOnlyList<SessionListItemDto> PendingAttendance,
    IReadOnlyList<DoubtListItemDto> UnresolvedDoubts,
    IReadOnlyList<SubmissionToGradeDto> SubmissionsToGrade,
    IReadOnlyList<AiDraftSummaryWithSessionDto> PendingAiApprovals,
    IReadOnlyList<StatDto> Stats,
    // Classes of the last three days that were held (someone attended) and have no shared class report yet, newest first.
    IReadOnlyList<ClassWithoutReportDto>? ClassesWithoutReport = null);

public sealed record ClassWithoutReportDto(Guid SessionId, string Title, bool HasDraft);

public sealed record SubmissionToGradeDto(Guid SubmissionId, Guid AssignmentId, string AssignmentTitle, string StudentName, DateTime? SubmittedAtUtc, bool IsLate);
public sealed record AiDraftSummaryWithSessionDto(Guid DraftId, Guid SessionId, string SessionTitle, DateTime CreatedAtUtc);

public sealed record StudentDashboardDto(
    string FirstName,
    SessionListItemDto? NextSession,
    IReadOnlyList<SessionListItemDto> UpcomingSessions,
    IReadOnlyList<AssignmentListItemDto> DueAssignments,
    IReadOnlyList<DoubtListItemDto> OpenDoubts,
    IReadOnlyList<RecentContentDto> RecentContent,
    ProgressDto Progress,
    IReadOnlyList<NotificationDto> Notifications,
    LastHomeworkDto? LastHomework = null);

public sealed record RecentContentDto(string Kind, Guid Id, Guid SessionId, string Title, string SessionTitle, DateTime AtUtc);

public sealed record ExamResultItemDto(Guid ExamId, string ExamTitle, DateTime? SubmittedAtUtc, decimal? Score, decimal TotalMarks);

public sealed record AttendanceSummaryDto(int Present, int Late, int Absent, int Excused, int Unmarked, double? AttendanceRatePercent);
public sealed record SessionTypeCountDto(SessionType SessionType, int Sessions, int StudentPlaces);
public sealed record AlertDto(string Severity, string Message, string? Link);
public sealed record ActivityDto(DateTime AtUtc, string Summary, string? UserName);

// ---------- Progress & reports ----------

/// <summary>Evidence-based progress. Each metric documents how it is calculated; no composite score is invented.</summary>
public sealed record ProgressDto(
    Guid StudentId,
    MetricDto Attendance,
    MetricDto AssignmentsSubmitted,
    MetricDto AverageAssignmentMark,
    MetricDto AverageExamScore,
    MetricDto OpenDoubts,
    MetricDto LessonsAttended,
    MetricDto ActiveWeeks);

public sealed record MetricDto(string Label, string Value, string HowCalculated, double? Percent = null);

public sealed record ReportQuery
{
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public Guid? TeacherId { get; init; }
    public Guid? BatchId { get; init; }
    public SessionType? SessionType { get; init; }
}

public sealed record InstitutionReportDto(
    DateOnly From, DateOnly To,
    IReadOnlyList<SessionTypeCountDto> SessionsByType,
    AttendanceSummaryDto Attendance,
    IReadOnlyList<TeacherReportRowDto> Teachers,
    IReadOnlyList<BatchReportRowDto> Batches,
    DoubtReportDto Doubts,
    AssignmentReportDto Assignments,
    MoneyReportDto? Money = null,
    IReadOnlyList<SubjectReportRowDto>? Subjects = null);

/// <summary>Per teacher in the period. HoursTaught = completed classes; HoursMissed = cancelled because the teacher was
/// absent; Earned = HoursTaught × the rate on each class's day (admins only; null for others).</summary>
public sealed record TeacherReportRowDto(Guid TeacherId, string TeacherName, int SessionsDelivered, int SessionsCancelled, double? AttendanceRatePercent, int DoubtsResolved, double? AvgDoubtResolutionHours, int SubmissionsGraded,
    decimal HoursTaught = 0, decimal HoursMissed = 0, decimal? Earned = null);

/// <summary>
/// Money and hours for the period (admins only). ClassesHeld/HoursTaught = completed classes; FeesCollected = fee payments
/// dated in the period; SalaryPaid = teacher payments dated in the period; PendingFees and SalaryDue are today's totals
/// (fees still owed on active packages; salary earned to date not yet paid, summed over teachers who are owed).
/// </summary>
public sealed record MoneyReportDto(string CurrencyCode, int ClassesHeld, decimal HoursTaught, decimal FeesCollected, decimal SalaryPaid, decimal PendingFees, decimal SalaryDue);

/// <summary>Per subject in the period: completed classes, their hours, and who was involved.</summary>
public sealed record SubjectReportRowDto(Guid SubjectId, string SubjectName, string? CourseName, int Classes, decimal Hours, int Students, IReadOnlyList<string> Teachers);
public sealed record BatchReportRowDto(Guid BatchId, string BatchName, int Students, int Sessions, double? AttendanceRatePercent);
public sealed record DoubtReportDto(int Raised, int Resolved, int Open, double? AvgResolutionHours);
public sealed record AssignmentReportDto(int Published, int ExpectedSubmissions, int Submitted, int Graded, int Late);
