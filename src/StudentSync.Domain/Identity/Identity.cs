using Microsoft.AspNetCore.Identity;

namespace StudentSync.Domain.Identity;

public enum UserRole
{
    SuperAdmin,
    InstitutionAdmin,
    Teacher,
    Student,
    Parent,
    /// <summary>Marketing team (owner decision 2026-11-24): works only with enquiries (leads), calls and campaigns.</summary>
    Marketing,
    /// <summary>HR and accounts (owner decision 2026-12-22): money (fees, payouts, expenses, commissions) and HR records (leave, attendance figures). No learning data, messages or settings.</summary>
    HrAccounts
}

/// <summary>
/// A login account. Institution users always have a TenantId; platform super admins have none.
/// Email uniqueness is tenant-scoped: (TenantId, NormalizedEmail).
/// </summary>
public class AppUser : IdentityUser<Guid>
{
    public Guid? TenantId { get; set; }
    public string FullName { get; set; } = "";
    public UserRole Role { get; set; }
    /// <summary>IANA time-zone id used to display times to this user, e.g. "Asia/Dubai".</summary>
    public string TimeZoneId { get; set; } = "UTC";
    public string PreferredLanguage { get; set; } = "en";
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
    /// <summary>When the one-time password this account still has was issued; null once the person chose their own.</summary>
    public DateTime? TemporaryPasswordSetAtUtc { get; set; }
    /// <summary>Sign-ins issued before this moment are refused (the account was switched off, or its password was reset or changed).</summary>
    public DateTime? SessionsEndedAtUtc { get; set; }
    /// <summary>True for fictional development/demo accounts created by the demo seeder.</summary>
    public bool IsDemo { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastLoginAtUtc { get; set; }
    /// <summary>Optional profile photo (a private StoredFile with purpose Avatar). Who may see it is decided server-side.</summary>
    public Guid? PhotoFileId { get; set; }
}

public class RefreshToken
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    /// <summary>SHA-256 of the opaque token; the raw token is never stored.</summary>
    public string TokenHash { get; set; } = "";
    /// <summary>All tokens issued by rotation from one login share a family; reuse of a rotated token revokes the family.</summary>
    public Guid FamilyId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
    public string? RevokedReason { get; set; }
    public Guid? ReplacedByTokenId { get; set; }
    public string? CreatedByIp { get; set; }
    public string? ClientName { get; set; }

    public bool IsActive(DateTime nowUtc) => RevokedAtUtc is null && ExpiresAtUtc > nowUtc;
}

/// <summary>Fine-grained permissions. Role names alone are never used for authorization decisions.</summary>
public static class Permissions
{
    public const string PlatformTenantsManage = "platform.tenants.manage";
    public const string PlatformPlansManage = "platform.plans.manage";
    public const string PlatformAuditView = "platform.audit.view";
    public const string PlatformMonitor = "platform.monitor";

    public const string InstitutionSettingsManage = "institution.settings.manage";
    public const string InstitutionAuditView = "institution.audit.view";
    public const string ReportsView = "reports.view";

    public const string UsersManage = "users.manage";
    public const string UsersView = "users.view";
    public const string AcademicsManage = "academics.manage";
    public const string AcademicsView = "academics.view";

    public const string SessionsManageAll = "sessions.manage_all";
    public const string SessionsManageOwn = "sessions.manage_own";
    public const string SessionsView = "sessions.view";
    public const string AttendanceMark = "attendance.mark";

    public const string ContentManage = "content.manage";
    public const string ContentView = "content.view";
    public const string RecordingsManage = "recordings.manage";
    public const string ConsentGive = "consent.give";

    public const string AssignmentsManage = "assignments.manage";
    public const string AssignmentsSubmit = "assignments.submit";
    public const string ExamsManage = "exams.manage";
    public const string ExamsTake = "exams.take";

    public const string DoubtsAsk = "doubts.ask";
    public const string DoubtsAnswer = "doubts.answer";

    public const string MessagesSend = "messages.send";
    public const string AnnouncementsPublish = "announcements.publish";

    public const string AiReview = "ai.review";
    public const string AiConfigure = "ai.configure";
    public const string AiAssistantUse = "ai.assistant.use";

    public const string ProgressViewOwn = "progress.view_own";
    /// <summary>Record, review and resolve a student's weak subjects, goals and observations (admins; teachers for students they teach).</summary>
    public const string LearningNeedsManage = "learning_needs.manage";
    /// <summary>A student reporting or withdrawing their own weak subjects.</summary>
    public const string LearningNeedsSelf = "learning_needs.self";
    public const string ChildrenView = "children.view";
    /// <summary>A family's say: rate a teacher of the student, ask the centre for another teacher (students and parents) or for a meeting (parents).</summary>
    public const string FamilyUse = "family.use";
    /// <summary>Leads, their calls/follow-ups and campaigns (admins and the marketing team). Gives no access to students, fees or classes.</summary>
    public const string MarketingManage = "marketing.manage";
    /// <summary>The centre's money: fees and hour packages, salaries and pay rates, expenses, commissions, finance figures (admins and HR &amp; accounts).</summary>
    public const string FinanceManage = "finance.manage";
    /// <summary>HR records: leave of teachers and staff, attendance figures, commission rules (admins and HR &amp; accounts).</summary>
    public const string HrManage = "hr.manage";
    /// <summary>Play &amp; learn: write puzzles and see students' stars (teachers and the admin).</summary>
    public const string PlayManage = "play.manage";
    /// <summary>Play &amp; learn: play games, solve puzzles and earn stars (students).</summary>
    public const string PlayUse = "play.use";
}

public static class RolePermissions
{
    private static readonly Dictionary<UserRole, HashSet<string>> Matrix = new()
    {
        [UserRole.SuperAdmin] =
        [
            Permissions.PlatformTenantsManage, Permissions.PlatformPlansManage,
            Permissions.PlatformAuditView, Permissions.PlatformMonitor,
        ],
        [UserRole.InstitutionAdmin] =
        [
            Permissions.InstitutionSettingsManage, Permissions.InstitutionAuditView, Permissions.ReportsView,
            Permissions.UsersManage, Permissions.UsersView, Permissions.AcademicsManage, Permissions.AcademicsView,
            Permissions.SessionsManageAll, Permissions.SessionsManageOwn, Permissions.SessionsView, Permissions.AttendanceMark,
            Permissions.ContentManage, Permissions.ContentView, Permissions.RecordingsManage, Permissions.ConsentGive,
            Permissions.AssignmentsManage, Permissions.ExamsManage, Permissions.DoubtsAnswer,
            Permissions.MessagesSend, Permissions.AnnouncementsPublish, Permissions.AiReview, Permissions.AiConfigure,
            Permissions.LearningNeedsManage, Permissions.MarketingManage, Permissions.FinanceManage, Permissions.HrManage,
            Permissions.PlayManage,
        ],
        [UserRole.Teacher] =
        [
            Permissions.UsersView, Permissions.AcademicsView,
            Permissions.SessionsManageOwn, Permissions.SessionsView, Permissions.AttendanceMark,
            Permissions.ContentManage, Permissions.ContentView, Permissions.RecordingsManage,
            Permissions.AssignmentsManage, Permissions.ExamsManage, Permissions.DoubtsAnswer,
            Permissions.MessagesSend, Permissions.AnnouncementsPublish, Permissions.AiReview, Permissions.LearningNeedsManage,
            Permissions.PlayManage,
        ],
        [UserRole.Student] =
        [
            Permissions.AcademicsView, Permissions.SessionsView, Permissions.ContentView, Permissions.ConsentGive,
            Permissions.AssignmentsSubmit, Permissions.ExamsTake, Permissions.DoubtsAsk,
            Permissions.MessagesSend, Permissions.AiAssistantUse, Permissions.ProgressViewOwn, Permissions.LearningNeedsSelf,
            Permissions.PlayUse, Permissions.FamilyUse,
        ],
        // Parents read about their own verified children and nothing else: no messages, consent, classes or files.
        // The API also refuses a parent every address outside the family area (ParentGate), whatever a service allows.
        [UserRole.Parent] = [Permissions.ChildrenView, Permissions.FamilyUse],
        // Least privilege: the marketing team sees enquiries only — no students, teachers, classes, fees or messages.
        [UserRole.Marketing] = [Permissions.MarketingManage],
        // HR & accounts: money and HR records only — no student or teacher profiles, classes, marks, messages or settings.
        [UserRole.HrAccounts] = [Permissions.FinanceManage, Permissions.HrManage],
    };

    private static readonly IReadOnlySet<string> Nothing = new HashSet<string>();

    /// <summary>An unknown role holds nothing.</summary>
    public static IReadOnlySet<string> For(UserRole role) => Matrix.TryGetValue(role, out var held) ? held : Nothing;

    public static bool Has(UserRole role, string permission) => For(role).Contains(permission);

    public static IEnumerable<string> All => Matrix.Values.SelectMany(p => p).Distinct().Order();
}
