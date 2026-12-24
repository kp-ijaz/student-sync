using StudentSync.Contracts;

namespace StudentSync.Web.Services;

public static class EnquiryFields
{
    public static readonly IReadOnlyList<string> StandardClasses = Enumerable.Range(1, 12).Select(n => $"Class {n}").ToArray();

    // The lead stores the topic, an optional fallback class, subject and message in 300 characters.
    // Reserve 10 for the topic, 8 for the class and 9 for the three separators.
    public static int MessageLimit(IReadOnlyList<SiteOfferingDto> offerings) =>
        300 - 27 - Math.Max(20, offerings.Select(o => o.Subject.Length).DefaultIfEmpty().Max());

    public static string? Interest(string? topic, string? grade, string? subject, string? message)
    {
        var details = new List<string>();
        if (topic is "Admissions" or "Fees" or "Other" or "Free demo") details.Add(topic);
        if (grade is not null && StandardClasses.Contains(grade)) details.Add(grade);
        if (!string.IsNullOrWhiteSpace(subject)) details.Add(subject.Trim());
        if (!string.IsNullOrWhiteSpace(message)) details.Add(message.Trim());
        return details.Count > 0 ? string.Join(" — ", details) : null;
    }
}
