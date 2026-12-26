using StudentSync.Contracts;

namespace StudentSync.Web.Services;

public static class EnquiryFields
{
    public static readonly IReadOnlyList<string> StandardClasses = Enumerable.Range(1, 12).Select(n => $"Class {n}").ToArray();

    // The lead stores the topic, an optional fallback class, subject and message in 300 characters.
    // Reserve 10 for the topic, 8 for the class and 9 for the three separators.
    public static int MessageLimit(IReadOnlyList<SiteOfferingDto> offerings) =>
        300 - 27 - Math.Max(20, offerings.Select(o => o.Subject.Length).DefaultIfEmpty().Max());

    /// <summary>How an enquiry sent from a blog post starts: the marketing team sees which article brought it.</summary>
    public const string BlogMark = "Blog: ";

    /// <summary>A post's address as it arrives from a form, or null when it is not one (letters, digits, hyphens).</summary>
    public static string? PostSlug(string? post) =>
        post is { Length: > 0 and <= 90 } && post.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-') ? post : null;

    public static string? Interest(string? topic, string? grade, string? subject, string? message, string? post = null)
    {
        var details = new List<string>();
        if (PostSlug(post) is { } slug) details.Add(BlogMark + slug);
        if (topic is "Admissions" or "Fees" or "Other" or "Free demo") details.Add(topic);
        if (grade is not null && StandardClasses.Contains(grade)) details.Add(grade);
        if (!string.IsNullOrWhiteSpace(subject)) details.Add(subject.Trim());
        if (!string.IsNullOrWhiteSpace(message)) details.Add(message.Trim());
        // The lead keeps 300 characters; with a long post address in front, the end of the message gives way.
        var text = string.Join(" — ", details);
        return details.Count == 0 ? null : text.Length <= 300 ? text : text[..300].TrimEnd();
    }
}
