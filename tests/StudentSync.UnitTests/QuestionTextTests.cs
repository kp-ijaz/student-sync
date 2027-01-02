using StudentSync.Application.Assessments;

namespace StudentSync.UnitTests;

/// <summary>Reading typed, pasted or uploaded questions for an admission paper: what is read, and that no answer is ever guessed.</summary>
public class QuestionTextTests
{
    [Fact]
    public void Questions_are_read_with_their_options_and_no_answer_is_guessed()
    {
        var sections = QuestionText.Parse("1. What is the full form of GDP?\n   A. Gross Domestic Product\n   B. General Domestic Production\n\n2) Two plus two?\n(a) 3\n(b) 4\n");
        var questions = Assert.Single(sections).Questions;
        Assert.Equal(2, questions.Count);
        Assert.Equal("What is the full form of GDP?", questions[0].Stem);
        Assert.Equal(["Gross Domestic Product", "General Domestic Production"], questions[0].Options);
        Assert.Equal(["3", "4"], questions[1].Options);
        Assert.All(questions, q => Assert.Empty(q.Correct));
    }

    [Fact]
    public void Headings_start_sections_and_two_heading_lines_are_one_heading()
    {
        var sections = QuestionText.Parse("Class 12\nAccountancy\n1. One?\nA. x\nB. y\nEconomics – Class 12\n1. Two?\nA. x\nB. y");
        Assert.Equal(["Class 12 · Accountancy", "Economics – Class 12"], sections.Select(s => s.Heading));
        Assert.All(sections, s => Assert.Single(s.Questions));
    }

    [Theory]
    [InlineData("Answer: B", new[] { 1 })]
    [InlineData("answer - a, c", new[] { 0, 2 })]
    [InlineData("Ans: A and C", new[] { 0, 2 })]
    [InlineData("Correct answer: Third", new[] { 2 })]
    [InlineData("Answer: Z", new int[0])]
    [InlineData("Answer: something else", new int[0])]
    public void An_answer_line_marks_the_options_it_names(string line, int[] expected)
    {
        var q = QuestionText.Parse($"1. Pick\nA. First\nB. Second\nC. Third\n{line}")[0].Questions[0];
        Assert.Equal(expected, q.Correct.Order());
        Assert.Equal(3, q.Options.Count);
    }

    [Fact]
    public void A_star_or_tick_marks_an_option_and_is_not_part_of_its_words()
    {
        var q = QuestionText.Parse("1. Pick\nA. *First\nB. Second ✓\nC. Third")[0].Questions[0];
        Assert.Equal(["First", "Second", "Third"], q.Options);
        Assert.Equal([0, 1], q.Correct);
    }

    [Fact]
    public void A_further_line_before_the_options_belongs_to_the_question()
    {
        var q = QuestionText.Parse("1. Read this:\nx = 5\nA. one\nB. two")[0].Questions[0];
        Assert.Equal("Read this:\nx = 5", q.Stem);
    }

    [Fact]
    public void Symbols_are_kept_as_options()
    {
        var q = QuestionText.Parse("3. Equality?\n   A. !=\n   B. =\n   C. ===\n   D. ==")[0].Questions[0];
        Assert.Equal(["!=", "=", "===", "=="], q.Options);
    }

    [Fact]
    public void Text_without_questions_and_too_many_of_anything_are_handled()
    {
        Assert.Empty(QuestionText.Parse(null));
        Assert.Empty(QuestionText.Parse("Just a heading\nand some words"));
        var many = string.Join("\n", Enumerable.Range(1, 400).Select(i => $"{i % 900}. Q\nA. x\nB. y"));
        Assert.Equal(QuestionText.MaxQuestions, QuestionText.Parse(many).Sum(s => s.Questions.Count));
        var wide = "1. Q\n" + string.Join("\n", "ABCDEFGH".Select(c => $"{c}. o")) + "\nA. ninth";
        Assert.Equal(QuestionText.MaxOptions, QuestionText.Parse(wide)[0].Questions[0].Options.Count);
    }

    /// <summary>The question lists kept in docs/admission-tests are read whole, and carry no answers (the admin marks them).</summary>
    [Theory]
    [InlineData("class-11.txt", new[] { 5, 4, 4, 7 })]
    [InlineData("class-12.txt", new[] { 5, 5, 5, 5 })]
    public void The_centres_question_lists_are_read_whole(string file, int[] perSubject)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StudentSync.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var sections = QuestionText.Parse(File.ReadAllText(Path.Combine(dir.FullName, "docs", "admission-tests", file)));
        Assert.Equal(perSubject, sections.Select(s => s.Questions.Count));
        Assert.All(sections, s => Assert.False(string.IsNullOrWhiteSpace(s.Heading)));
        Assert.All(sections.SelectMany(s => s.Questions), q => { Assert.InRange(q.Options.Count, 2, 4); Assert.Empty(q.Correct); Assert.Equal(q.Options.Count, q.Options.Distinct().Count()); });
    }
}
