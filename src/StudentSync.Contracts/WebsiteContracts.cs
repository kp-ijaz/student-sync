namespace StudentSync.Contracts;

// The institute's public website (owner request 2026-11-27).

/// <summary>One entry of a website list: a highlight, a step, a question, a quote or a headline figure.</summary>
public record SiteItemDto(string Title, string Text);

/// <summary>What the admin writes and chooses. Everything else on the website comes from the working records.</summary>
public record SiteContentDto
{
    public string? Headline { get; init; }
    public string? Intro { get; init; }
    public string? About { get; init; }
    public string? Phone { get; init; }
    public string? WhatsApp { get; init; }
    public string? Email { get; init; }
    public string? Address { get; init; }
    public Guid? HeroImageId { get; init; }
    public Guid? AboutImageId { get; init; }
    public IReadOnlyList<SiteItemDto> Highlights { get; init; } = [];
    public IReadOnlyList<SiteItemDto> Steps { get; init; } = [];
    public IReadOnlyList<SiteItemDto> Faqs { get; init; } = [];
    /// <summary>Title is who said it, Text is what they said.</summary>
    public IReadOnlyList<SiteItemDto> Testimonials { get; init; } = [];
    /// <summary>The institute's own figures, e.g. Title "100%", Text "pass rate in Class 10, 2026".</summary>
    public IReadOnlyList<SiteItemDto> Results { get; init; } = [];
    /// <summary>Teachers who appear on the website, in this order. Nobody appears unless chosen.</summary>
    public IReadOnlyList<Guid> TeacherIds { get; init; } = [];
    public bool ShowStudentCount { get; init; }
    public bool ShowTeacherCount { get; init; } = true;
    public bool ShowSubjectCount { get; init; } = true;
    public bool ShowClassCount { get; init; }
    /// <summary>The "1:1 one teacher, one student" badge.</summary>
    public bool ShowComparison { get; init; } = true;
    /// <summary>Interactive screenshots of the student web app using the demo account.</summary>
    public bool ShowPlatformTour { get; init; } = true;
    /// <summary>The section about the student's own sign-in.</summary>
    public bool ShowPortal { get; init; }
    /// <summary>The chapter list on each class and subject page, from the subject catalogue.</summary>
    public bool ShowSyllabus { get; init; } = true;
    public int? EstablishedYear { get; init; }
    public string? OpeningHours { get; init; }
    /// <summary>What tuition costs, in the admin's own words (e.g. "From ₹400 an hour, paid as hour packages"). Shown as written.</summary>
    public string? Fees { get; init; }
    /// <summary>The privacy page is published only when this has text.</summary>
    public string? Privacy { get; init; }
    /// <summary>Title and description for search engines; the headline and introduction are used when empty.</summary>
    public string? SearchTitle { get; init; }
    public string? SearchDescription { get; init; }
}

public record SiteStatDto(string Value, string Label);

/// <summary>A teacher as the public sees them: no id, phone, email or employee code.</summary>
public record SiteTeacherDto(string Name, string Slug, string? PhotoUrl, string? Specialisations, string? Bio, int? ExperienceYears, string? Languages,
    IReadOnlyList<string> Qualifications, IReadOnlyList<string> Subjects);

/// <summary>A class and subject the institute teaches. Teachers holds the page addresses of the shown teachers who take it.</summary>
public record SiteOfferingDto(string Grade, string GradeSlug, string Subject, string SubjectSlug, IReadOnlyList<string> Syllabi, IReadOnlyList<string> Teachers,
    IReadOnlyList<string> Chapters);

public record PublicSiteDto(string Code, string InstituteName, SiteContentDto Content, string? HeroImageUrl, string? AboutImageUrl,
    IReadOnlyList<SiteStatDto> Stats, IReadOnlyList<SiteTeacherDto> Teachers, IReadOnlyList<SiteOfferingDto> Offerings, bool EnquiryOpen)
{
    public IReadOnlyList<LookupItem> EnquiryGrades { get; init; } = [];

    /// <summary>The institute's time zone, so dates on the website are the institute's days.</summary>
    public string TimeZoneId { get; init; } = "UTC";

    /// <summary>Published blog posts, newest first, without their text.</summary>
    public IReadOnlyList<SitePostSummaryDto> Posts { get; init; } = [];
}

public record SiteTeacherOptionDto(Guid Id, string Name, string? Specialisations, int SubjectCount, bool HasPhoto);

public record SiteEditorDto(string Code, bool Published, bool EnquiryOpen, SiteContentDto Content, IReadOnlyList<SiteTeacherOptionDto> Teachers,
    string? HeroImageUrl, string? AboutImageUrl, string? RowVersion)
{
    /// <summary>The institute's time zone: publishing dates of blog posts are clock times there.</summary>
    public string TimeZoneId { get; init; } = "UTC";
}

public record SaveSiteRequest(bool Published, SiteContentDto Content, string? RowVersion);

public record SiteImageDto(Guid Id, string Url);

// ---------- Blog ----------

/// <summary>A published blog post as listed on the website. UpdatedAtUtc is set only when it was changed after it came out.</summary>
public record SitePostSummaryDto(string Slug, string Title, string Summary, DateTime PublishedAtUtc, DateTime? UpdatedAtUtc, string? CoverUrl,
    IReadOnlyList<string> Topics, int ReadMinutes);

/// <summary>A published blog post with its text (plain text with light formatting, never HTML).</summary>
public record SitePostDto(string Slug, string Title, string Summary, string Body, DateTime PublishedAtUtc, DateTime? UpdatedAtUtc, string? CoverUrl,
    IReadOnlyList<string> Topics, int ReadMinutes);

/// <summary>Scheduled: published, with a date that has not come yet. Enquiries: leads sent from the form under this post.</summary>
public record SitePostListItemDto(Guid Id, string Title, string Slug, bool Published, DateTime? PublishedAtUtc, DateTime ChangedAtUtc, int Words)
{
    public bool Scheduled { get; init; }
    public int Enquiries { get; init; }
    /// <summary>For a starter article: its place in the suggested order of publishing (0 first). Null for the admin's own posts.</summary>
    public int? StarterOrder { get; init; }
}

public record SitePostEditDto(Guid Id, string Title, string Slug, string Summary, string Body, string? Keywords, Guid? CoverImageId, string? CoverUrl,
    bool Published, DateTime? PublishedAtUtc, DateTime ChangedAtUtc, string RowVersion)
{
    /// <summary>The publishing date as a clock time at the institute (<see cref="TimeZoneId"/>), for the date field.</summary>
    public DateTime? PublishOn { get; init; }
    public string TimeZoneId { get; init; } = "UTC";
    public bool Scheduled { get; init; }
}

/// <summary>Slug is the post's address; leave it empty to make one from the title.</summary>
/// <summary>
/// PublishOn is a clock time at the institute: empty publishes now (or keeps the date the post already has); a later
/// time publishes the post by itself then; an earlier one back-dates it.
/// </summary>
public record SaveSitePostRequest(string Title, string? Slug, string Summary, string Body, string? Keywords, Guid? CoverImageId, bool Published, string? RowVersion,
    DateTime? PublishOn = null);

public record StarterPostsResult(int Added);

/// <summary>
/// Publishes drafts in the order given. EveryDays 0 puts them all on the website now; otherwise the first goes out now
/// and each next one that many days after the one before, by itself. A draft that already carries a publishing date
/// keeps it and takes no place in that sequence. Every id must still be a draft, or nothing is published.
/// </summary>
public record PublishDraftsRequest(IReadOnlyList<Guid> Ids, int EveryDays = 0);

public record PublishDraftsResult(int Published, int Scheduled);
