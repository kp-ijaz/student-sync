using StudentSync.Domain.Common;

namespace StudentSync.Domain.Website;

/// <summary>
/// The institute's public website (owner request 2026-11-27). One row per institute. Only the admin's own words,
/// pictures and choices are stored here; teachers, classes, subjects and counts are read live from the working records.
/// </summary>
public class PublicSite : TenantEntity
{
    /// <summary>Whether anyone without a sign-in can see the website. Off until the admin publishes it.</summary>
    public bool IsPublished { get; set; }
    public string ContentJson { get; set; } = "{}";
}

/// <summary>
/// An article on the public website's blog (owner request 2026-12-27). Written by the admin; a draft until published.
/// Visitors see a post only while it is published and the website itself is published.
/// </summary>
public class SitePost : TenantEntity
{
    public const int MaxTitle = 110, MaxSlug = 90, MaxSummary = 200, MaxBody = 20000, MaxKeywords = 200, MaxPosts = 200;

    public string Title { get; set; } = "";
    /// <summary>The last part of the post's address: lower-case letters, digits and hyphens; unique in the institute.</summary>
    public string Slug { get; set; } = "";
    /// <summary>One or two sentences: the description in search results and on the blog list.</summary>
    public string Summary { get; set; } = "";
    /// <summary>Plain text with the light formatting of <see cref="PostMarkup"/>. Never HTML.</summary>
    public string Body { get; set; } = "";
    /// <summary>Topics, separated by commas ("class 10 maths, cbse").</summary>
    public string? Keywords { get; set; }
    public Guid? CoverImageId { get; set; }
    public bool IsPublished { get; set; }
    /// <summary>When it was first published; kept when the post is edited, so its date does not jump.</summary>
    public DateTime? PublishedAtUtc { get; set; }
    /// <summary>Words in <see cref="Body"/>, kept so lists need not load every article to say how long it is.</summary>
    public int WordCount { get; set; }

    public static int Words(string? body) => (body ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>An address part from a title: "Class 10 Maths: 5 tips!" → "class-10-maths-5-tips".</summary>
    public static string SlugFrom(string? text)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var ch in (text ?? "").Trim().ToLowerInvariant())
        {
            if (ch is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
            if (sb.Length >= MaxSlug) break;
        }
        return sb.ToString().Trim('-');
    }

    /// <summary>The topics as a clean list: trimmed, no empties, no repeats, at most 12.</summary>
    public static IReadOnlyList<string> Topics(string? keywords) =>
        (keywords ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();

    /// <summary>Reading time at about 200 words a minute, at least one minute.</summary>
    public static int ReadMinutes(string? body) => ReadMinutes(Words(body));
    public static int ReadMinutes(int words) => Math.Max(1, (int)Math.Ceiling(words / 200.0));
}

/// <summary>
/// Turns a post's plain text into safe HTML. Everything is HTML-encoded first, so nothing typed can become markup; then
/// only this is recognised: a line starting "## " or "### " is a heading, lines starting "- " are a list, lines
/// starting "1. " a numbered list, lines starting "> " a quote, a blank line ends a paragraph, **bold**, and
/// [words](address) for a link to an https address or a page of this website (starting "/"). Each "## " heading gets
/// an id made from its words, so a contents list can jump to it.
/// </summary>
public static partial class PostMarkup
{
    public static string ToHtml(string? text)
    {
        var html = new System.Text.StringBuilder();
        var paragraph = new List<string>();
        var quote = new List<string>();
        var ids = new HashSet<string>();
        string? list = null;
        // A blank line inside a list: the list stays open until the next line shows whether it goes on ("1. a", blank, "2. b").

        void EndParagraph()
        {
            if (paragraph.Count == 0) return;
            html.Append("<p>").Append(string.Join("<br />", paragraph.Select(Inline))).Append("</p>");
            paragraph.Clear();
        }
        void EndQuote()
        {
            if (quote.Count == 0) return;
            html.Append("<blockquote><p>").Append(string.Join("<br />", quote.Select(Inline))).Append("</p></blockquote>");
            quote.Clear();
        }
        void EndList()
        {
            if (list is null) return;
            html.Append("</").Append(list).Append('>');
            list = null;
        }
        void Item(string tag, string content)
        {
            EndParagraph();
            EndQuote();
            if (list != tag) { EndList(); html.Append('<').Append(tag).Append('>'); list = tag; }
            html.Append("<li>").Append(Inline(content)).Append("</li>");
        }

        foreach (var raw in (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) { EndParagraph(); EndQuote(); }
            else if (line.StartsWith("### ", StringComparison.Ordinal)) { EndParagraph(); EndList(); EndQuote(); html.Append("<h3>").Append(Inline(line[4..])).Append("</h3>"); }
            else if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                EndParagraph(); EndList(); EndQuote();
                html.Append("<h2 id=\"").Append(HeadingId(line[3..], ids)).Append("\">").Append(Inline(line[3..])).Append("</h2>");
            }
            else if (line.StartsWith("> ", StringComparison.Ordinal) || line == ">") { EndParagraph(); EndList(); quote.Add(line[1..]); }
            else if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal)) Item("ul", line[2..]);
            else if (Numbered().Match(line) is { Success: true } m) Item("ol", line[m.Length..]);
            else { EndList(); EndQuote(); paragraph.Add(line); }
        }
        EndParagraph();
        EndList();
        EndQuote();
        return html.ToString();
    }

    /// <summary>The "## " headings in order, each with the id <see cref="ToHtml"/> gives it: the post's contents list.</summary>
    public static IReadOnlyList<(string Id, string Title)> Headings(string? text)
    {
        var ids = new HashSet<string>();
        return (text ?? "").Replace('\r', '\n').Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("## ", StringComparison.Ordinal))
            .Select(l => (HeadingId(l[3..], ids), ToPlainText(l[3..]))).ToList();
    }

    /// <summary>
    /// The questions a post answers: each "## " heading that ends with "?" (a number in front, as in "3. Why?", is
    /// dropped), with the plain text below it up to the next heading. Search engines and AI assistants are given
    /// these as question-and-answer data, so only what a reader also sees on the page is included.
    /// </summary>
    public static IReadOnlyList<(string Question, string Answer)> Questions(string? text)
    {
        var found = new List<(string, string)>();
        string? question = null;
        var answer = new List<string>();
        void End()
        {
            var said = ToPlainText(string.Join('\n', answer));
            // A very long answer is left out, never shortened: the data must say what the page says.
            if (question is not null && said.Length is > 0 and <= MaxAnswer) found.Add((question, said));
            (question, answer) = (null, []);
        }
        foreach (var line in (text ?? "").Replace('\r', '\n').Split('\n').Select(l => l.Trim()))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal) || line.StartsWith("### ", StringComparison.Ordinal))
            {
                End();
                var heading = ToPlainText(line);
                heading = heading[Numbered().Match(heading).Length..];
                if (line.StartsWith("## ", StringComparison.Ordinal) && heading.EndsWith('?')) question = heading;
            }
            else if (question is not null) answer.Add(line);
        }
        End();
        return found;
    }

    private const int MaxAnswer = 1200;

    /// <summary>
    /// The questions of a post that is itself a list of questions and answers: three or more, and at least half of
    /// its "## " headings. An article that merely asks one or two things along the way gives none, so a page is
    /// described as questions and answers only when a reader would call it that.
    /// </summary>
    public static IReadOnlyList<(string Question, string Answer)> Faq(string? text)
    {
        var asked = Questions(text);
        return asked.Count >= 3 && asked.Count * 2 >= Headings(text).Count ? asked : [];
    }

    /// <summary>
    /// Typed text as one line of a plain-text list (the website's guide for AI assistants): no line breaks, and
    /// nothing that could start a heading, a quote, a list item or a link of its own.
    /// </summary>
    public static string GuideLine(string? text) =>
        string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Replace('[', '(').Replace(']', ')').TrimStart('#', '>', '-', '*', ' ');

    // Letters and digits only, so the id is safe inside an attribute; a repeated heading gets "-2", "-3"…
    // The "s-" in front keeps a heading from taking an id the page itself uses (such as "site-main").
    private static string HeadingId(string heading, HashSet<string> used)
    {
        var slug = SitePost.SlugFrom(ToPlainText(heading));
        var first = "s-" + (slug.Length == 0 ? "section" : slug);
        var id = first;
        for (var n = 2; !used.Add(id); n++) id = $"{first}-{n}";
        return id;
    }

    /// <summary>The text without any formatting marks, for descriptions and word counts.</summary>
    public static string ToPlainText(string? text)
    {
        var plain = Link().Replace(text ?? "", "$1").Replace("**", "");
        return string.Join(' ', plain.Split('\n').Select(l => l.Trim().TrimStart('#', '-', '*', '>').Trim()).Where(l => l.Length > 0));
    }

    private static string Inline(string text)
    {
        // Links are lifted out first and put back last, so a bold mark can never land inside an address or split a tag.
        var links = new List<string>();
        var encoded = Link().Replace(System.Net.WebUtility.HtmlEncode(text.Replace(Mark, ' ').Trim()), m =>
        {
            // The address was HTML-encoded with the rest; only https pages and this website's own pages become links.
            // A backslash is refused: browsers read "/\host" as another website.
            var href = m.Groups[2].Value;
            var outside = href.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            var own = href.StartsWith('/') && !href.StartsWith("//", StringComparison.Ordinal);
            if (!(outside || own) || href.Any(c => char.IsWhiteSpace(c) || c == '\\')) return m.Groups[1].Value;
            links.Add($"<a href=\"{href}\"{(outside ? " rel=\"noopener nofollow\" target=\"_blank\"" : "")}>{Bold().Replace(m.Groups[1].Value, "<strong>$1</strong>")}</a>");
            return $"{Mark}{links.Count - 1}{Mark}";
        });
        encoded = Bold().Replace(encoded, "<strong>$1</strong>");
        return Lifted().Replace(encoded, m => links[int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)]);
    }

    // Stands in for a lifted link; removed from typed text first, so it cannot be typed.
    private const char Mark = '\u0001';
    [System.Text.RegularExpressions.GeneratedRegex("\u0001(\\d+)\u0001")]
    private static partial System.Text.RegularExpressions.Regex Lifted();
    [System.Text.RegularExpressions.GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial System.Text.RegularExpressions.Regex Bold();
    [System.Text.RegularExpressions.GeneratedRegex(@"\[([^\[\]]+)\]\(([^()\s]+)\)")]
    private static partial System.Text.RegularExpressions.Regex Link();
    [System.Text.RegularExpressions.GeneratedRegex(@"^\d{1,2}[.)]\s+")]
    private static partial System.Text.RegularExpressions.Regex Numbered();
}
