using System.Text.RegularExpressions;

namespace StudentSync.Application.Assessments;

/// <summary>One choice question read from typed or pasted text. <see cref="Correct"/> holds the positions of the options marked right (empty: not marked yet).</summary>
public sealed record ParsedQuestion(string Stem, List<string> Options, List<int> Correct);

/// <summary>The questions under one heading (a subject, usually).</summary>
public sealed record ParsedSection(string Heading, List<ParsedQuestion> Questions);

/// <summary>
/// Reads choice questions from plain text, the way people type a question paper:
/// <code>
/// Economics
/// 1. What is the full form of GDP?
///    A. Gross Domestic Product
///    B. General Domestic Production
///    Answer: A
/// </code>
/// A line that is neither a numbered question nor a lettered option starts a new section (or continues the question
/// above it, before its first option). The right answer is optional here: "Answer: B" (or "Answer: A, C"), or a star
/// before or after the option. Nothing is guessed: a question without a marked answer comes back without one.
/// </summary>
public static partial class QuestionText
{
    public const int MaxChars = 200_000;
    public const int MaxQuestions = 300;
    public const int MaxOptions = 8;

    [GeneratedRegex(@"^(?:Q(?:uestion)?\s*)?(\d{1,3})\s*[.):]\s*(\S.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex QuestionLine();

    [GeneratedRegex(@"^\(?([A-Ha-h])\s*[.):]\s*(\S.*)$")]
    private static partial Regex OptionLine();

    [GeneratedRegex(@"^(?:ans(?:wer)?s?|key|correct(?:\s+answers?)?)\s*[:\-–]\s*(\S.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex AnswerLine();

    public static List<ParsedSection> Parse(string? text)
    {
        var sections = new List<ParsedSection>();
        ParsedSection? section = null;
        ParsedQuestion? question = null;
        var count = 0;
        foreach (var raw in (text ?? "").Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            if (question is not null && AnswerLine().Match(line) is { Success: true } answer)
            {
                foreach (var i in Letters(answer.Groups[1].Value, question.Options)) if (!question.Correct.Contains(i)) question.Correct.Add(i);
                continue;
            }
            if (QuestionLine().Match(line) is { Success: true } q)
            {
                if (++count > MaxQuestions) break;
                section ??= Add(sections, "");
                section.Questions.Add(question = new ParsedQuestion(q.Groups[2].Value.Trim(), [], []));
                continue;
            }
            if (question is not null && OptionLine().Match(line) is { Success: true } o && question.Options.Count < MaxOptions)
            {
                var (option, marked) = Unstar(o.Groups[2].Value.Trim());
                if (marked) question.Correct.Add(question.Options.Count);
                question.Options.Add(option);
                continue;
            }
            // Before its first option, a further line belongs to the question.
            if (question is not null && question.Options.Count == 0)
            {
                section!.Questions[^1] = question = question with { Stem = question.Stem + "\n" + line };
                continue;
            }
            // A heading: a new section, or one more line of a heading that has no questions yet ("Class 12" then "Accountancy").
            if (section is not null && section.Questions.Count == 0)
                sections[^1] = section = section with { Heading = section.Heading.Length == 0 ? line : section.Heading + " · " + line };
            else section = Add(sections, line);
            question = null;
        }
        return sections.Where(s => s.Questions.Count > 0).ToList();
    }

    private static ParsedSection Add(List<ParsedSection> sections, string heading)
    {
        var s = new ParsedSection(heading, []);
        sections.Add(s);
        return s;
    }

    private static (string Text, bool Marked) Unstar(string option)
    {
        var marked = option.StartsWith('*') || option.EndsWith('*') || option.EndsWith('✓') || option.EndsWith('✔');
        return (option.Trim('*', '✓', '✔', ' '), marked);
    }

    /// <summary>"B", "b)", "A, C", "A and C" → positions; anything else (an option's own words) is matched to that option.</summary>
    private static IEnumerable<int> Letters(string value, List<string> options)
    {
        var parts = value.Split([',', '/', ';', '&', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => !p.Equals("and", StringComparison.OrdinalIgnoreCase)).Select(p => p.Trim('(', ')', '.')).ToList();
        if (parts.Count > 0 && parts.All(p => p.Length == 1 && char.ToUpperInvariant(p[0]) is >= 'A' and <= 'H'))
            return parts.Select(p => char.ToUpperInvariant(p[0]) - 'A').Where(i => i < options.Count);
        var same = options.FindIndex(x => x.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase));
        return same >= 0 ? [same] : [];
    }
}
