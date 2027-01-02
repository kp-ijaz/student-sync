using StudentSync.Domain.Common;
using StudentSync.Domain.Play;

namespace StudentSync.UnitTests;

/// <summary>Play &amp; learn rules (owner request 2026-12-22): stars, answers, streaks, badges and the daily puzzles.</summary>
public sealed class PlayRulesTests
{
    private static DateOnly D(int day) => new(2027, 3, day);
    private static PuzzleQuestion Q(AnswerKind kind, string answer, params string[] options) => new("?", kind, [.. options], answer);

    [Fact]
    public void A_hint_costs_one_star_and_a_shown_answer_earns_none()
    {
        Assert.Equal(3, PlayRules.PuzzleStars(3, false, false));
        Assert.Equal(2, PlayRules.PuzzleStars(3, true, false));
        Assert.Equal(1, PlayRules.PuzzleStars(1, true, false));
        Assert.Equal(0, PlayRules.PuzzleStars(3, false, true));
        // A slip is free; each further wrong try costs a star, never below one; trying everything earns nothing.
        Assert.Equal(3, PlayRules.PuzzleStars(3, false, false, wrongTries: 1));
        Assert.Equal(2, PlayRules.PuzzleStars(3, false, false, wrongTries: 2));
        Assert.Equal(1, PlayRules.PuzzleStars(3, true, false, wrongTries: 4));
        Assert.Equal(0, PlayRules.PuzzleStars(3, false, false, wrongTries: PlayRules.WrongTriesForNoStars));
    }

    [Fact]
    public void Games_earn_more_on_harder_levels_and_nothing_when_lost()
    {
        foreach (var game in new[] { GameKind.Sudoku, GameKind.WordSearch, GameKind.WordGuess })
        {
            Assert.Equal(new[] { 1, 2, 3 }, new[] { 1, 2, 3 }.Select(l => PlayRules.GameStars(game, l, true)));
            Assert.Equal(0, PlayRules.GameStars(game, 3, false));
        }
        Assert.Equal(new[] { 2, 3, 5 }, new[] { 1, 2, 3 }.Select(l => PlayRules.GameStars(GameKind.Chess, l, true)));
        Assert.Equal(1, PlayRules.GameStars(GameKind.Chess, 3, false, draw: true));
        Assert.Equal(0, PlayRules.GameStars(GameKind.Chess, 3, false));
    }

    [Theory]
    [InlineData("Class 3", PuzzleLevel.Junior)]
    [InlineData("Grade 5", PuzzleLevel.Junior)]
    [InlineData("Class 7 B", PuzzleLevel.Middle)]
    [InlineData("10th", PuzzleLevel.Senior)]
    [InlineData("Class 12", PuzzleLevel.Senior)]
    public void The_class_band_comes_from_the_number_in_the_class_name(string name, PuzzleLevel band) => Assert.Equal(band, PlayRules.Band(name));

    [Fact]
    public void A_class_without_a_number_sees_every_puzzle()
    {
        Assert.Null(PlayRules.Band("Foundation"));
        Assert.Null(PlayRules.Band(null));
        Assert.Null(PlayRules.Band("Class 40"));
        Assert.True(PlayRules.Suits(PuzzleLevel.Senior, null));
        Assert.True(PlayRules.Suits(PuzzleLevel.Everyone, PuzzleLevel.Junior));
        Assert.True(PlayRules.Suits(PuzzleLevel.Junior, PuzzleLevel.Junior));
        Assert.False(PlayRules.Suits(PuzzleLevel.Senior, PuzzleLevel.Junior));
    }

    [Fact]
    public void Answers_are_compared_without_case_spacing_or_punctuation()
    {
        Assert.True(PlayRules.IsCorrect(Q(AnswerKind.Text, "an egg|egg"), "  An  EGG! "));
        Assert.True(PlayRules.IsCorrect(Q(AnswerKind.Text, "an egg|egg"), "egg."));
        Assert.False(PlayRules.IsCorrect(Q(AnswerKind.Text, "an egg|egg"), "eggs"));
        Assert.True(PlayRules.IsCorrect(Q(AnswerKind.Number, "1000"), "1,000"));
        Assert.True(PlayRules.IsCorrect(Q(AnswerKind.Number, "0.5"), " 0.50 "));
        Assert.False(PlayRules.IsCorrect(Q(AnswerKind.Number, "5"), "five"));
        Assert.True(PlayRules.IsCorrect(Q(AnswerKind.Choice, "Tuesday", "Monday", "Tuesday"), "tuesday"));
        Assert.False(PlayRules.IsCorrect(Q(AnswerKind.Choice, "Tuesday", "Monday", "Tuesday"), ""));
    }

    [Fact]
    public void Questions_are_checked_before_saving()
    {
        PlayRules.Validate([Q(AnswerKind.Number, "42"), Q(AnswerKind.Choice, "B", "A", "B"), Q(AnswerKind.Text, "egg")]);
        Assert.Throws<DomainException>(() => PlayRules.Validate([]));
        Assert.Throws<DomainException>(() => PlayRules.Validate(Enumerable.Repeat(Q(AnswerKind.Text, "x"), Puzzle.MaxQuestions + 1).ToList()));
        Assert.Throws<DomainException>(() => PlayRules.Validate([Q(AnswerKind.Number, "many")]));
        Assert.Throws<DomainException>(() => PlayRules.Validate([Q(AnswerKind.Choice, "C", "A", "B")]));
        Assert.Throws<DomainException>(() => PlayRules.Validate([Q(AnswerKind.Choice, "A", "A")]));
        Assert.Throws<DomainException>(() => PlayRules.Validate([Q(AnswerKind.Text, " ")]));
        Assert.Throws<DomainException>(() => PlayRules.Validate([new PuzzleQuestion(" ", AnswerKind.Text, [], "x")]));
    }

    [Fact]
    public void A_streak_counts_days_in_a_row_and_survives_until_the_end_of_today()
    {
        Assert.Equal(0, PlayRules.Streak([], D(10)));
        Assert.Equal(3, PlayRules.Streak([D(8), D(9), D(10)], D(10)));
        Assert.Equal(2, PlayRules.Streak([D(8), D(9)], D(10)));      // nothing yet today: yesterday's streak still stands
        Assert.Equal(0, PlayRules.Streak([D(7), D(8)], D(10)));      // a day was missed
        Assert.Equal(1, PlayRules.Streak([D(5), D(6), D(7), D(10)], D(10)));
        Assert.Equal(3, PlayRules.BestStreak([D(5), D(6), D(7), D(10), D(10)]));
        Assert.Equal(0, PlayRules.BestStreak([]));
    }

    [Fact]
    public void Badges_are_earned_from_what_was_done()
    {
        Assert.DoesNotContain(PlayRules.Badges(new PlayStats(0, 0, 0, 0, 0, 0, 0, 0)), b => b.Earned);
        var some = PlayRules.Badges(new PlayStats(Stars: 30, BestStreak: 3, PuzzlesSolved: 10, VideoQuizzes: 0, Sudokus: 5, WordGames: 0, ChessWins: 1, HardWins: 0));
        Assert.Equal(["chess", "first", "stars25", "streak3", "sudoku", "thinker"], some.Where(b => b.Earned).Select(b => b.Key).Order());
        Assert.All(PlayRules.Badges(new PlayStats(100, 7, 10, 3, 5, 5, 1, 1)), b => Assert.True(b.Earned));
        Assert.Equal(11, some.Count);
    }

    [Fact]
    public void The_leaderboard_shows_a_first_name_only()
    {
        Assert.Equal("Aisha", PlayRules.FirstName("  Aisha Khan (Demo Student)"));
        Assert.Equal("Student", PlayRules.FirstName("  "));
        Assert.Equal(20, PlayRules.FirstName(new string('a', 40)).Length);
    }

    [Fact]
    public void The_same_seed_always_gives_the_same_numbers()
    {
        var a = new StableRandom("Sudoku:1:20270310");
        var b = new StableRandom("Sudoku:1:20270310");
        var c = new StableRandom("Sudoku:1:20270311");
        var first = Enumerable.Range(0, 20).Select(_ => a.Next(1000)).ToList();
        Assert.Equal(first, Enumerable.Range(0, 20).Select(_ => b.Next(1000)));
        Assert.NotEqual(first, Enumerable.Range(0, 20).Select(_ => c.Next(1000)));
        Assert.All(first, n => Assert.InRange(n, 0, 999));
        // The hash must never change between runs or machines, or today's puzzle would differ per server.
        Assert.Equal(StableRandom.Hash("abc"), StableRandom.Hash("abc"));
        Assert.Equal(0x1A47E90Bu, StableRandom.Hash("abc"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_sudoku_is_valid_repeatable_and_has_one_solution(int level)
    {
        var p = Sudoku.Generate($"Sudoku:{level}:20270310", level);
        Assert.Equal(p.GivensText, Sudoku.Generate($"Sudoku:{level}:20270310", level).GivensText);
        Assert.NotEqual(p.GivensText, Sudoku.Generate($"Sudoku:{level}:20270311", level).GivensText);
        Assert.Equal(81, p.Givens.Length);
        Assert.True(p.Givens.Count(g => g != 0) >= Sudoku.GivensFor(level));
        for (var i = 0; i < 81; i++) if (p.Givens[i] != 0) Assert.Equal(p.Solution[i], p.Givens[i]);
        for (var n = 0; n < 9; n++)
        {
            Assert.Equal(9, Enumerable.Range(0, 9).Select(c => p.Solution[n * 9 + c]).Distinct().Count());
            Assert.Equal(9, Enumerable.Range(0, 9).Select(r => p.Solution[r * 9 + n]).Distinct().Count());
            Assert.Equal(9, Enumerable.Range(0, 9).Select(k => p.Solution[(n / 3 * 3 + k / 3) * 9 + n % 3 * 3 + k % 3]).Distinct().Count());
        }
        Assert.Equal(1, CountSolutions((int[])p.Givens.Clone(), 2));

        var solved = string.Concat(p.Solution);
        Assert.True(Sudoku.IsSolved(p, solved));
        Assert.False(Sudoku.IsSolved(p, p.GivensText));
        Assert.False(Sudoku.IsSolved(p, solved[..80]));
        Assert.False(Sudoku.IsSolved(p, null));
        var wrong = solved.ToCharArray();
        (wrong[0], wrong[1]) = (wrong[1], wrong[0]);
        Assert.False(Sudoku.IsSolved(p, new string(wrong)));
    }

    private static int CountSolutions(int[] g, int limit)
    {
        var i = Array.IndexOf(g, 0);
        if (i < 0) return 1;
        int r = i / 9, c = i % 9, count = 0;
        for (var d = 1; d <= 9 && count < limit; d++)
        {
            var ok = true;
            for (var k = 0; k < 9 && ok; k++)
                ok = g[r * 9 + k] != d && g[k * 9 + c] != d && g[(r / 3 * 3 + k / 3) * 9 + c / 3 * 3 + k % 3] != d;
            if (!ok) continue;
            g[i] = d;
            count += CountSolutions(g, limit - count);
            g[i] = 0;
        }
        return count;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_word_search_hides_every_word_where_it_says(int level)
    {
        for (var day = 1; day <= 28; day++)
        {
            var seed = $"WordSearch:{level}:202703{day:00}";
            var p = WordSearch.Generate(seed, level);
            var (size, words) = WordSearch.Shape(level);
            Assert.Equal(size, p.Rows.Length);
            Assert.All(p.Rows, row => { Assert.Equal(size, row.Length); Assert.All(row, ch => Assert.InRange(ch, 'A', 'Z')); });
            Assert.Equal(words, p.Words.Count);
            Assert.Equal(words, p.Words.Distinct().Count());
            Assert.Equal(p.Rows, WordSearch.Generate(seed, level).Rows);
            foreach (var w in p.Placements)
            {
                int r2 = w.Row + w.StepRow * (w.Word.Length - 1), c2 = w.Col + w.StepCol * (w.Word.Length - 1);
                Assert.Equal(w.Word, WordSearch.WordBetween(p, w.Row, w.Col, r2, c2));
                Assert.Equal(w.Word, WordSearch.WordBetween(p, r2, c2, w.Row, w.Col));   // dragged the other way
                if (level == 1) Assert.True(w.StepRow >= 0 && w.StepCol >= 0 && w.StepRow + w.StepCol == 1);
                if (level == 2) Assert.True(w.StepRow >= 0 && w.StepCol >= 0);
            }
            var lines = p.Placements.Select(w => (w.Row, w.Col, w.Row + w.StepRow * (w.Word.Length - 1), w.Col + w.StepCol * (w.Word.Length - 1))).ToList();
            Assert.True(WordSearch.AllFound(p, lines));
            Assert.False(WordSearch.AllFound(p, lines.Skip(1)));
            Assert.False(WordSearch.AllFound(p, lines.Skip(1).Append(lines[1])));       // the same word twice is not two words
        }
    }

    [Fact]
    public void A_line_that_is_not_straight_or_is_off_the_grid_finds_nothing()
    {
        var p = WordSearch.Generate("WordSearch:1:20270310", 1);
        Assert.Null(WordSearch.WordBetween(p, 0, 0, 2, 5));
        Assert.Null(WordSearch.WordBetween(p, -1, 0, 0, 3));
        Assert.Null(WordSearch.WordBetween(p, 0, 0, 0, 99));
    }

    [Fact]
    public void Guess_the_word_marks_each_letter_and_counts_repeats_once()
    {
        const LetterMark A = LetterMark.Absent, P = LetterMark.Present, C = LetterMark.Correct;
        Assert.Equal([C, C, C, C, C], WordGuess.Mark("LEARN", "LEARN"));
        Assert.Equal([A, A, A, A, A], WordGuess.Mark("LEARN", "STUDY"));
        Assert.Equal([P, C, P, A, A], WordGuess.Mark("LEARN", "RELLS"));    // one L in the answer: only the first L is marked
        Assert.Equal([A, A, C, A, A], WordGuess.Mark("CLASS", "ZZAZZ"));
        Assert.Equal([P, A, A, A, C], WordGuess.Mark("CLASS", "SOXXS"));    // two S in the answer: one placed, one elsewhere
        Assert.Equal([A, P, A, C, A], WordGuess.Mark("ANGLE", "XEXLX"));
    }

    [Fact]
    public void Guess_the_word_picks_a_word_of_the_right_length_and_accepts_letters_only()
    {
        for (var level = 1; level <= 3; level++)
        {
            var word = WordGuess.Pick($"WordGuess:{level}:20270310", level);
            Assert.Equal(WordGuess.Letters(level), word.Length);
            Assert.Equal(word, WordGuess.Pick($"WordGuess:{level}:20270310", level));
            Assert.Equal(word, WordGuess.Clean($" {word.ToLowerInvariant()} ", word.Length));
        }
        Assert.Null(WordGuess.Clean("AB1D", 4));
        Assert.Null(WordGuess.Clean("ABC", 4));
        Assert.Null(WordGuess.Clean(null, 4));
        Assert.Equal(40, Enumerable.Range(1, 400).Select(d => WordGuess.Pick($"WordGuess:2:{d}", 2)).Distinct().Count());
    }
}
