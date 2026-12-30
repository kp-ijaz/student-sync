using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Application.Content;
using StudentSync.Contracts;
using StudentSync.Domain.Academics;
using StudentSync.Domain.Content;
using StudentSync.Domain.Identity;
using StudentSync.Domain.People;
using StudentSync.Domain.Scheduling;
using StudentSync.Domain.Tenancy;
using StudentSync.Domain.Website;

namespace StudentSync.Application.Website;

/// <summary>
/// The public website (owner request 2026-11-27). The admin writes the text, uploads pictures and chooses which
/// teachers appear; classes, subjects and counts are read live. Anonymous visitors only ever get a published site, and
/// only what is on it: no ids of people, no contact details of teachers, and students only as a total.
/// </summary>
public sealed class WebsiteService(IAppDbContext db, ICurrentUser user, ITenantContext tenant, AccessPolicy access, AuditService audit,
    FileService files, IFileStorage storage, IClock clock, PhotoUrls photos, SitePostService posts)
{
    public const int MaxItems = 12;
    public const int MaxTeachers = 30;
    private const int MaxChapters = 40;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ---------- Admin ----------

    public async Task<SiteEditorDto> EditorAsync(CancellationToken ct)
    {
        access.Require(Permissions.InstitutionSettingsManage);
        var t = await db.Tenants.FirstAsync(x => x.Id == user.TenantId, ct);
        var site = await db.PublicSites.FirstOrDefaultAsync(ct);
        var content = site is null ? StarterContent() : Read(site);
        var teachers = await db.Teachers.Where(x => x.Status == PersonStatus.Active)
            .OrderBy(x => x.User!.FullName)
            .Select(x => new SiteTeacherOptionDto(x.Id, x.User!.FullName, x.Specialisations, db.TeacherSubjects.Count(s => s.TeacherId == x.Id), x.User!.PhotoFileId != null))
            .ToListAsync(ct);
        return new SiteEditorDto(t.Slug, site?.IsPublished ?? false, t.PublicEnquiryEnabled, content, teachers,
            photos.For(content.HeroImageId), photos.For(content.AboutImageId), site is null ? null : RowVersions.Encode(site.RowVersion))
        {
            TimeZoneId = ZonedTime.TryFind(t.DefaultTimeZoneId, out _) ? t.DefaultTimeZoneId : "UTC",
        };
    }

    public async Task SaveAsync(SaveSiteRequest r, CancellationToken ct)
    {
        access.Require(Permissions.InstitutionSettingsManage);
        var content = await CleanAsync(r.Content ?? throw RequestValidationException.For("content", "Content is required."), ct);
        var site = await db.PublicSites.FirstOrDefaultAsync(ct);
        var before = site is null ? new SiteContentDto() : Read(site);
        var wasPublished = site?.IsPublished ?? false;
        if (site is null) db.PublicSites.Add(site = new PublicSite());
        else RowVersions.Apply(db, site, r.RowVersion);
        site.IsPublished = r.Published;
        site.ContentJson = JsonSerializer.Serialize(content, Json);

        // Pictures that are no longer used are retired, so their old links stop working.
        var dropped = new[] { before.HeroImageId, before.AboutImageId }.OfType<Guid>()
            .Where(id => id != content.HeroImageId && id != content.AboutImageId).ToList();
        foreach (var file in await db.Files.Where(f => dropped.Contains(f.Id) && f.Purpose == FilePurpose.SiteImage && f.DeletedAtUtc == null).ToListAsync(ct))
            file.DeletedAtUtc = clock.UtcNow;

        var change = wasPublished == r.Published ? "updated" : r.Published ? "published" : "unpublished";
        audit.Record($"website.{change}", "PublicSite", site.Id, $"{content.TeacherIds.Count} teacher(s) shown");
        await db.SaveChangesAsync(ct);
    }

    public async Task<SiteImageDto> UploadImageAsync(Stream content, string fileName, string contentType, long length, CancellationToken ct)
    {
        access.Require(Permissions.InstitutionSettingsManage);
        var file = await files.UploadAsync(content, fileName, contentType, length, FilePurpose.SiteImage, ct);
        return new SiteImageDto(file.Id, photos.For(file.Id)!);
    }

    /// <summary>The website as it will look, from the saved content, whether or not it is published.</summary>
    public async Task<PublicSiteDto> PreviewAsync(CancellationToken ct)
    {
        access.Require(Permissions.InstitutionSettingsManage);
        var t = await db.Tenants.FirstAsync(x => x.Id == user.TenantId, ct);
        var site = await db.PublicSites.FirstOrDefaultAsync(ct);
        return await BuildAsync(t, site is null ? StarterContent() : Read(site), photos.For, ct);
    }

    // ---------- Anonymous visitors ----------

    public async Task<PublicSiteDto> PublicAsync(string code, CancellationToken ct)
    {
        var t = await CentreAsync(code, ct);
        using var _ = tenant.BeginScope(t.Id);
        var content = await PublishedContentAsync(ct);
        return await BuildAsync(t, content, id => id is { } f ? $"/api/v1/public/site/{t.Slug}/images/{f}" : null, ct);
    }

    /// <summary>A picture that is on the published website right now; any other file id is "not found".</summary>
    public async Task<(Stream Content, string ContentType)> PublicImageAsync(string code, Guid fileId, CancellationToken ct)
    {
        var t = await CentreAsync(code, ct);
        using var _ = tenant.BeginScope(t.Id);
        var content = await PublishedContentAsync(ct);
        var shown = fileId == content.HeroImageId || fileId == content.AboutImageId
            || await db.Teachers.AnyAsync(x => content.TeacherIds.Contains(x.Id) && x.Status == PersonStatus.Active && x.User!.PhotoFileId == fileId, ct)
            || await db.SitePosts.AnyAsync(p => p.IsPublished && p.PublishedAtUtc <= clock.UtcNow && p.CoverImageId == fileId, ct);
        var file = shown ? await db.Files.FirstOrDefaultAsync(f => f.Id == fileId && f.DeletedAtUtc == null, ct) : null;
        if (file is null) throw new NotFoundException("Image");
        return (await storage.OpenReadAsync(file.StorageKey, ct), file.ContentType);
    }

    /// <summary>Addresses of published websites, for the sitemap. Nothing else about them.</summary>
    public async Task<IReadOnlyList<string>> PublishedCodesAsync(CancellationToken ct) =>
        await db.Tenants.Where(t => t.Status == TenantStatus.Active && db.PublicSites.IgnoreQueryFilters().Any(s => s.TenantId == t.Id && s.IsPublished))
            .Select(t => t.Slug).ToListAsync(ct);

    private async Task<Tenant> CentreAsync(string code, CancellationToken ct)
    {
        code = (code ?? "").Trim().ToLowerInvariant();
        return await db.Tenants.FirstOrDefaultAsync(x => x.Slug == code && x.Status == TenantStatus.Active, ct) ?? throw new NotFoundException("Website");
    }

    // Unknown institute and "not published" look the same from outside.
    private async Task<SiteContentDto> PublishedContentAsync(CancellationToken ct) =>
        await db.PublicSites.FirstOrDefaultAsync(x => x.IsPublished, ct) is { } site ? Read(site) : throw new NotFoundException("Website");

    // ---------- Building the page ----------

    private async Task<PublicSiteDto> BuildAsync(Tenant t, SiteContentDto content, Func<Guid?, string?> imageUrl, CancellationToken ct)
    {
        // Only active teachers: a deleted, inactive or suspended teacher leaves the website at once.
        var teaching = await (
            from ts in db.TeacherSubjects
            join teacher in db.Teachers on ts.TeacherId equals teacher.Id
            join subject in db.Subjects on ts.SubjectId equals subject.Id
            join course in db.Courses on subject.CourseId equals course.Id
            join grade in db.GradeLevels on course.GradeLevelId equals (Guid?)grade.Id
            where teacher.Status == PersonStatus.Active && subject.Status == CatalogStatus.Active && course.Status == CatalogStatus.Active
            select new
            {
                ts.TeacherId,
                SubjectId = subject.Id,
                Subject = subject.Name,
                Grade = grade.Name,
                grade.SortOrder,
                Syllabus = db.Curricula.Where(c => c.Id == course.CurriculumId).Select(c => c.Name).FirstOrDefault(),
            }).ToListAsync(ct);

        var shownIds = content.TeacherIds.ToList();
        var rows = await db.Teachers.Where(x => shownIds.Contains(x.Id) && x.Status == PersonStatus.Active)
            .Select(x => new
            {
                x.Id,
                x.User!.FullName,
                x.User!.PhotoFileId,
                x.Specialisations,
                x.Bio,
                x.ExperienceYears,
                x.Languages,
                Qualifications = x.Qualifications.OrderBy(q => q.SortOrder).Select(q => q.Title).ToList(),
            }).ToListAsync(ct);
        rows = rows.OrderBy(x => shownIds.IndexOf(x.Id)).ToList();

        var slugs = new Dictionary<Guid, string>();
        foreach (var x in rows.OrderBy(x => x.Id))
        {
            var (slug, n) = (Slug(x.FullName), 2);
            while (slugs.ContainsValue(slug)) slug = $"{Slug(x.FullName)}-{n++}";
            slugs[x.Id] = slug;
        }

        var subjectIds = content.ShowSyllabus ? teaching.Select(a => a.SubjectId).Distinct().ToList() : [];
        var chapters = await db.Chapters.Where(c => subjectIds.Contains(c.SubjectId))
            .Select(c => new { c.SubjectId, c.Title, c.SortOrder }).ToListAsync(ct);

        var teachers = rows.Select(x => new SiteTeacherDto(x.FullName, slugs[x.Id], imageUrl(x.PhotoFileId), x.Specialisations, x.Bio, x.ExperienceYears, x.Languages, x.Qualifications,
            teaching.Where(a => a.TeacherId == x.Id).OrderBy(a => a.SortOrder).ThenBy(a => a.Subject).Select(a => $"{a.Grade} {a.Subject}").Distinct().ToList())).ToList();

        var offerings = teaching
            .GroupBy(a => (a.Grade, a.SortOrder, a.Subject))
            .OrderBy(g => g.Key.SortOrder).ThenBy(g => g.Key.Subject)
            .Select(g => new SiteOfferingDto(g.Key.Grade, Slug(g.Key.Grade), g.Key.Subject, Slug(g.Key.Subject),
                g.Select(a => a.Syllabus).OfType<string>().Distinct().Order().ToList(),
                g.Select(a => slugs.GetValueOrDefault(a.TeacherId)).OfType<string>().Distinct().ToList(),
                chapters.Where(c => g.Any(a => a.SubjectId == c.SubjectId)).OrderBy(c => c.SortOrder).ThenBy(c => c.Title)
                    .Select(c => c.Title).Distinct().Take(MaxChapters).ToList()))
            .ToList();

        var stats = new List<SiteStatDto>();
        void Stat(bool show, int count, string many)
        {
            if (show && IsHeadlineCount(count)) stats.Add(new SiteStatDto(count.ToString(System.Globalization.CultureInfo.InvariantCulture), many));
        }
        if (content.ShowStudentCount) Stat(true, await db.Students.CountAsync(s => s.Status == PersonStatus.Active || s.Status == PersonStatus.OnHold, ct), "students learning with us");
        if (content.ShowTeacherCount) Stat(true, await db.Teachers.CountAsync(x => x.Status == PersonStatus.Active, ct), "teachers");
        Stat(content.ShowSubjectCount, offerings.Select(o => o.SubjectSlug).Distinct().Count(), "subjects");
        if (content.ShowClassCount) Stat(true, await db.Sessions.CountAsync(s => s.Status == SessionStatus.Completed, ct), "classes completed");

        return new PublicSiteDto(t.Slug, t.Name, content with { TeacherIds = [] }, imageUrl(content.HeroImageId), imageUrl(content.AboutImageId),
            stats, teachers, offerings, t.PublicEnquiryEnabled)
        {
            EnquiryGrades = t.PublicEnquiryEnabled
                ? await db.GradeLevels.OrderBy(g => g.SortOrder).Select(g => new LookupItem(g.Id, g.Name, null)).ToListAsync(ct)
                : [],
            Posts = await posts.SummariesAsync(imageUrl, ct),
            TimeZoneId = ZonedTime.TryFind(t.DefaultTimeZoneId, out _) ? t.DefaultTimeZoneId : "UTC",
        };
    }

    /// <summary>A figure of none or one ("1 teacher") says nothing good about a centre: a count is a headline from two upwards.</summary>
    public static bool IsHeadlineCount(int count) => count > 1;

    /// <summary>"Class 11" → "class-11". Letters of any script are kept.</summary>
    public static string Slug(string value)
    {
        var chars = value.Trim().ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark ? c : '-');
        return string.Join('-', new string(chars.ToArray()).Split('-', StringSplitOptions.RemoveEmptyEntries));
    }

    private static SiteContentDto Read(PublicSite site) => JsonSerializer.Deserialize<SiteContentDto>(site.ContentJson, Json) ?? new SiteContentDto();

    private async Task<SiteContentDto> CleanAsync(SiteContentDto c, CancellationToken ct)
    {
        var teacherIds = (c.TeacherIds ?? []).Distinct().ToList();
        if (teacherIds.Count > MaxTeachers) throw RequestValidationException.For("teacherIds", $"Show at most {MaxTeachers} teachers.");
        var known = await db.Teachers.Where(x => teacherIds.Contains(x.Id) && x.Status == PersonStatus.Active).Select(x => x.Id).ToListAsync(ct);
        // A picture belongs to one place: a blog post's picture cannot also be the site's, or removing one would take both.
        foreach (var (id, field) in new[] { (c.HeroImageId, "heroImageId"), (c.AboutImageId, "aboutImageId") })
            if (id is { } f && (!await db.Files.AnyAsync(x => x.Id == f && x.Purpose == FilePurpose.SiteImage && x.DeletedAtUtc == null, ct)
                    || await db.SitePosts.AnyAsync(p => p.CoverImageId == f, ct)))
                throw RequestValidationException.For(field, "Upload the picture again.");

        if (c.EstablishedYear is { } year && (year < 1950 || year > clock.UtcNow.Year))
            throw RequestValidationException.For("establishedYear", "Enter the year the institute started.");

        return c with
        {
            OpeningHours = Text.Optional(c.OpeningHours, "openingHours", 200),
            Fees = Text.Optional(c.Fees, "fees", 200),
            Privacy = Text.Optional(c.Privacy, "privacy", 6000),
            SearchTitle = Text.Optional(c.SearchTitle, "searchTitle", 70),
            SearchDescription = Text.Optional(c.SearchDescription, "searchDescription", 170),
            Headline = Text.Optional(c.Headline, "headline", 120),
            Intro = Text.Optional(c.Intro, "intro", 400),
            About = Text.Optional(c.About, "about", 3000),
            Phone = PhoneNumber(c.Phone, "phone"),
            WhatsApp = PhoneNumber(c.WhatsApp, "whatsApp"),
            Email = EmailAddress(c.Email),
            Address = Text.Optional(c.Address, "address", 300),
            Highlights = Items(c.Highlights, "highlights"),
            Steps = Items(c.Steps, "steps"),
            Faqs = Items(c.Faqs, "faqs"),
            Testimonials = Items(c.Testimonials, "testimonials"),
            Results = Items(c.Results, "results"),
            TeacherIds = teacherIds.Where(known.Contains).ToList(),
        };
    }

    private static List<SiteItemDto> Items(IReadOnlyList<SiteItemDto>? items, string field)
    {
        var filled = (items ?? []).Where(i => !string.IsNullOrWhiteSpace(i.Title) || !string.IsNullOrWhiteSpace(i.Text)).ToList();
        if (filled.Count > MaxItems) throw RequestValidationException.For(field, $"Add at most {MaxItems} entries.");
        return filled.Select(i => new SiteItemDto(Text.Required(i.Title, field, 150), Text.Required(i.Text, field, 600))).ToList();
    }

    private static string? PhoneNumber(string? value, string field)
    {
        var v = Text.Optional(value, field, 30);
        if (v is not null && (v.Count(char.IsDigit) < 6 || v.Any(ch => !(char.IsDigit(ch) || " +-()".Contains(ch)))))
            throw RequestValidationException.For(field, "Enter a phone number with the country code, for example +91 98765 43210.");
        return v;
    }

    private static string? EmailAddress(string? value)
    {
        var v = Text.Optional(value, "email", 256);
        if (v is not null && !(System.Net.Mail.MailAddress.TryCreate(v, out var parsed) && parsed.Address == v))
            throw RequestValidationException.For("email", "Enter a valid email address.");
        return v;
    }

    /// <summary>Starting words the admin can keep or change. Only things the system really does; no invented results or quotes.</summary>
    private static SiteContentDto StarterContent() => new()
    {
        Headline = "One-to-one online tuition",
        Intro = "Live classes with your own teacher, at times that suit you.",
        Highlights =
        [
            new("One teacher, one student", "Every class is one-to-one, at the student's own pace."),
            new("Hours you can use across subjects", "Buy a package of learning hours and use it for the subjects you need."),
            new("Notes and homework after class", "Teachers share what was taught and what to practise next."),
            new("Progress you can see", "Attendance, assignments and test results in one place."),
        ],
        Steps =
        [
            new("Send an enquiry", "Tell us the class and the subjects you need help with."),
            new("Talk to us", "We call you back and understand what the student finds difficult."),
            new("Meet your teacher", "We match a teacher and agree class days and times."),
            new("Start learning", "Join live classes and follow progress online."),
        ],
        Faqs =
        [
            new("Are classes one-to-one?", "Yes. Each class has one teacher and one student."),
            new("What do I need to join a class?", "A phone, tablet or computer with an internet connection. Your sign-in shows each class and how to join it."),
            new("Can a class time be changed?", "Yes. A student can ask from their sign-in to postpone or move a class, and the teacher replies."),
            new("Can I study more than one subject?", "Yes. Your learning hours can be used across the subjects you need, with a different teacher for each if that suits you."),
            new("How are fees charged?", "As prepaid learning-hour packages. Call us for the current rates."),
        ],
    };
}
