namespace StudentSync.Application.Common;

/// <summary>CSV cells for exports (attendance report, finance transactions): quoted when needed, formula injection neutralised.</summary>
public static class CsvText
{
    private static string TrimStart(this string s, Func<char, bool> skip)
    {
        var i = 0;
        while (i < s.Length && skip(s[i])) i++;
        return s[i..];
    }

    public static string Cell(string? v)
    {
        v ??= "";
        // A spreadsheet reads a cell that starts with one of these as a formula, also after leading spaces, tabs,
        // returns or other invisible characters, and some read the full-width forms of the signs the same way.
        var first = v.TrimStart(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '\u200B' or '\uFEFF');
        if ((first.Length > 0 && "=+-@\uFF1D\uFF0B\uFF0D\uFF20".Contains(first[0])) || (v.Length > 0 && char.IsControl(v[0]))) v = "'" + v;
        return v.Contains(',') || v.Contains('"') || v.Contains('\n') || v.Contains('\r') ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
    }

    public static string Row(params string?[] cells) => string.Join(",", cells.Select(Cell));
}
