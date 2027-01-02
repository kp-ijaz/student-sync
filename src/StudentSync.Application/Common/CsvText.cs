namespace StudentSync.Application.Common;

/// <summary>CSV cells for exports (attendance report, finance transactions): quoted when needed, formula injection neutralised.</summary>
public static class CsvText
{
    public static string Cell(string? v)
    {
        v ??= "";
        // A spreadsheet reads a cell that starts with one of these as a formula, also after leading spaces, tabs or a return.
        var first = v.TrimStart(' ', '\t', '\r', '\n');
        if ((first.Length > 0 && "=+-@".Contains(first[0])) || (v.Length > 0 && v[0] is '\t' or '\r')) v = "'" + v;
        return v.Contains(',') || v.Contains('"') || v.Contains('\n') || v.Contains('\r') ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
    }

    public static string Row(params string?[] cells) => string.Join(",", cells.Select(Cell));
}
