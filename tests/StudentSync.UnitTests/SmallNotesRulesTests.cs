using StudentSync.Application.Common;

namespace StudentSync.UnitTests;

public class SmallNotesRulesTests
{
    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("\t=HYPERLINK(1)", "'\t=HYPERLINK(1)")]
    [InlineData("  @sum", "'  @sum")]
    [InlineData("\uFF1D1+1", "'\uFF1D1+1")] // the full-width equals sign
    [InlineData("\u00A0\n-2+3", "\"'\u00A0\n-2+3\"")] // invisible characters first; quoted because of the line break
    [InlineData("Maths", "Maths")]
    [InlineData("a-b", "a-b")]
    public void A_cell_a_spreadsheet_would_run_is_made_plain_text(string value, string expected) => Assert.Equal(expected, CsvText.Cell(value));

    [Fact]
    public void A_cell_with_a_return_is_quoted() => Assert.Equal("\"a\rb\"", CsvText.Cell("a\rb"));
}
