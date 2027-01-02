using System.Text.RegularExpressions;

namespace StudentSync.Application.Assessments;

/// <summary>
/// The centre's own admission question lists (owner request 2027-01-02): one paper per class, read from
/// <c>docs/admission-tests</c>. They arrive without answers: the admin ticks the right answer of every question on the
/// paper, and until then the paper cannot be sent.
/// </summary>
public static partial class StarterAdmissionPapers
{
    public sealed record Starter(string Key, string Title, int Class, string File)
    {
        public List<ParsedSection> Sections() => QuestionText.Parse(Read(File));
    }

    public static readonly IReadOnlyList<Starter> All =
    [
        new("initial-class-11", "Initial Assessment – Class 11", 11, "class-11.txt"),
        new("initial-class-12", "Initial Assessment – Class 12", 12, "class-12.txt"),
    ];

    public const string Instructions = "Read each question carefully and choose the answer you think is right. Some questions say to select all correct answers. There are no negative marks.";

    private static string Read(string file)
    {
        using var stream = typeof(StarterAdmissionPapers).Assembly.GetManifestResourceStream($"AdmissionTests.{file}")
            ?? throw new InvalidOperationException($"The question list {file} is missing from the application.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"\s*[–-]\s*Class\s+\d+\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ClassSuffix();

    /// <summary>"Class 11", "Grade 11", "11": a class whose name carries this number as a word of its own.</summary>
    public static bool IsClass(string gradeName, int number) => Regex.IsMatch(gradeName, $@"(?<![\w]){number}(?![\w])");

    /// <summary>"Accountancy – Class 12" → "Accountancy".</summary>
    public static string SubjectOf(string heading) => ClassSuffix().Replace(heading, "").Trim();

    /// <summary>Names a centre may use for the same subject, most likely first.</summary>
    public static IReadOnlyList<string> NamesFor(string subject) => subject.ToLowerInvariant() switch
    {
        "accountancy" => ["Accountancy", "Accounting", "Accounts"],
        "business studies" => ["Business Studies", "Commerce", "Business"],
        "computer applications" => ["Computer Applications", "Computer Application", "Computer Science", "Informatics Practices", "Computer"],
        "computer science" => ["Computer Science", "Computer Applications", "Computer Application", "Informatics Practices", "Computer"],
        _ => [subject],
    };
}
