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
}

public record SiteTeacherOptionDto(Guid Id, string Name, string? Specialisations, int SubjectCount, bool HasPhoto);

public record SiteEditorDto(string Code, bool Published, bool EnquiryOpen, SiteContentDto Content, IReadOnlyList<SiteTeacherOptionDto> Teachers,
    string? HeroImageUrl, string? AboutImageUrl, string? RowVersion);

public record SaveSiteRequest(bool Published, SiteContentDto Content, string? RowVersion);

public record SiteImageDto(Guid Id, string Url);
