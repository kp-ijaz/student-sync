using System.Globalization;
using System.Text;
using StudentSync.Domain.Common;

namespace StudentSync.Domain.Play;

// Play & learn (owner request 2026-12-22): games and brain questions for students, with stars, streaks, badges, a
// leaderboard and prizes. Everything is decided on the server: a puzzle's answer never reaches the student before it
// is solved, and a game is checked (or played) by the API, so stars cannot be claimed without solving.

/// <summary>Question-based activities. They count as study, so the daily play limit does not apply to them.</summary>
public enum PuzzleKind { Teaser, Maths, VideoQuiz }

/// <summary>Which classes a puzzle suits. A student whose class is not known sees every puzzle.</summary>
public enum PuzzleLevel { Everyone, Junior, Middle, Senior }

public enum AnswerKind { Choice, Text, Number }

/// <summary>One question of a puzzle. <see cref="Answer"/>: the option text for a choice; for text, alternatives separated by "|".</summary>
public sealed record PuzzleQuestion(string Prompt, AnswerKind Kind, List<string> Options, string Answer, string? Explanation = null);

/// <summary>A brain teaser, a maths question or a video with questions. Built-in ones carry a key so the starter set is added once.</summary>
public class Puzzle : TenantEntity
{
    public const int MaxQuestions = 10;
    public PuzzleKind Kind { get; set; }
    public string Title { get; set; } = "";
    /// <summary>The story or instructions (plain text or Markdown).</summary>
    public string Body { get; set; } = "";
    public string? VideoUrl { get; set; }
    public PuzzleLevel Level { get; set; }
    /// <summary>Stars for solving it: 1 to 3.</summary>
    public int Stars { get; set; } = 1;
    public string? Hint { get; set; }
    public string QuestionsJson { get; set; } = "[]";
    public bool IsPublished { get; set; } = true;
    public string? BuiltInKey { get; set; }
    public Guid CreatedByUserId { get; set; }
}

/// <summary>One student's work on one puzzle (at most one row per pair).</summary>
public class PuzzleAttempt : TenantEntity
{
    public Guid PuzzleId { get; set; }
    public Guid StudentId { get; set; }
    public int Tries { get; set; }
    public bool HintUsed { get; set; }
    /// <summary>The student gave up and looked at the answer: no stars.</summary>
    public bool Revealed { get; set; }
    public bool Solved { get; set; }
    public int StarsEarned { get; set; }
    public DateTime? SolvedAtUtc { get; set; }
    /// <summary>The centre's calendar day it was solved on (streaks and "studied today").</summary>
    public DateOnly? SolvedOn { get; set; }
}

/// <summary>Games. The daily play limit applies to these.</summary>
public enum GameKind { Sudoku, WordSearch, WordGuess, Chess }

/// <summary>
/// One student's game of one kind and level on one day (at most one row): every student gets the same puzzle that day,
/// and its stars are earned once. <see cref="StateJson"/> holds the guesses (guess the word) or the moves (chess).
/// </summary>
public class GameRound : TenantEntity
{
    public Guid StudentId { get; set; }
    public GameKind Game { get; set; }
    public int Level { get; set; }
    public DateOnly Day { get; set; }
    public string StateJson { get; set; } = "[]";
    public bool Finished { get; set; }
    public bool Won { get; set; }
    public int StarsEarned { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
}

/// <summary>Seconds a student has played games on one day (at most one row per student and day).</summary>
public class PlayDay : TenantEntity
{
    public Guid StudentId { get; set; }
    public DateOnly Day { get; set; }
    public int Seconds { get; set; }
    public DateTime LastBeatUtc { get; set; }
}

/// <summary>The centre's rules for the games area (one row per institute).</summary>
public class PlaySettings : TenantEntity
{
    public const int MaxDailyMinutes = 240;
    public bool Enabled { get; set; } = true;
    /// <summary>Minutes of games per student per day; 0 = no limit.</summary>
    public int DailyMinutes { get; set; } = 30;
    /// <summary>Games open only after the student has studied that day (a class, an assignment, an exam or a brain question).</summary>
    public bool StudyFirst { get; set; } = true;
    public bool Leaderboard { get; set; } = true;
}

/// <summary>Something the centre gives for stars.</summary>
public class Prize : TenantEntity
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public int Stars { get; set; }
    public bool IsActive { get; set; } = true;
}

public enum PrizeClaimStatus { Requested, Given, Refused }

/// <summary>A student asks for a prize: the stars are held at once and returned if the admin refuses.</summary>
public class PrizeClaim : TenantEntity
{
    public Guid PrizeId { get; set; }
    public Guid StudentId { get; set; }
    public string PrizeName { get; set; } = "";
    public int Stars { get; set; }
    public PrizeClaimStatus Status { get; set; }
    public Guid? DecidedByUserId { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public string? Note { get; set; }
}

/// <summary>A badge a student has earned or is working towards.</summary>
public sealed record PlayBadge(string Key, string Name, string How, bool Earned);

/// <summary>What a student has done so far; badges are worked out from it.</summary>
public sealed record PlayStats(int Stars, int BestStreak, int PuzzlesSolved, int VideoQuizzes, int Sudokus, int WordGames, int ChessWins, int HardWins);

/// <summary>Pure rules (unit-tested).</summary>
public static class PlayRules
{
    public const int MaxGuesses = 6;

    /// <summary>Stars for a game won at a level (1 easy, 2 medium, 3 hard). Chess pays more: a game takes longer.</summary>
    public static int GameStars(GameKind game, int level, bool won, bool draw = false) => game switch
    {
        _ when !won && !(game == GameKind.Chess && draw) => 0,
        GameKind.Chess when draw => 1,
        GameKind.Chess => level switch { 1 => 2, 2 => 3, _ => 5 },
        _ => Math.Clamp(level, 1, 3),
    };

    /// <summary>Wrong tries from which a puzzle earns nothing: trying every choice in turn is not solving it.</summary>
    public const int WrongTriesForNoStars = 5;

    /// <summary>
    /// Stars for a puzzle: its value, one less when the hint was used and one less for each wrong try after the first
    /// (a slip is free), never below one. None when the answer was shown, or after
    /// <see cref="WrongTriesForNoStars"/> wrong tries.
    /// </summary>
    public static int PuzzleStars(int value, bool hintUsed, bool revealed, int wrongTries = 0) =>
        revealed || wrongTries >= WrongTriesForNoStars ? 0
        : Math.Max(1, Math.Clamp(value, 1, 3) - (hintUsed ? 1 : 0) - Math.Max(0, wrongTries - 1));

    /// <summary>The class band for a class name such as "Class 7" or "Grade 10"; empty when no number is in the name.</summary>
    public static PuzzleLevel? Band(string? className)
    {
        if (string.IsNullOrWhiteSpace(className)) return null;
        var digits = new string(className.SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit).ToArray());
        if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n is < 1 or > 12) return null;
        return n <= 5 ? PuzzleLevel.Junior : n <= 8 ? PuzzleLevel.Middle : PuzzleLevel.Senior;
    }

    public static bool Suits(PuzzleLevel puzzle, PuzzleLevel? student) => puzzle == PuzzleLevel.Everyone || student is null || puzzle == student;

    /// <summary>Lower case, no punctuation, single spaces: "  The  Egg! " equals "the egg".</summary>
    public static string Normalise(string? s)
    {
        var sb = new StringBuilder();
        var space = false;
        foreach (var c in (s ?? "").Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c is '.' or '-' or '/') { if (space && sb.Length > 0) sb.Append(' '); sb.Append(c); space = false; }
            else space = true;
        }
        return sb.ToString().Trim('.');
    }

    public static bool IsCorrect(PuzzleQuestion q, string? given)
    {
        if (string.IsNullOrWhiteSpace(given)) return false;
        if (q.Kind == AnswerKind.Number)
            return TryNumber(given, out var a) && TryNumber(q.Answer, out var b) && a == b;
        var mine = Normalise(given);
        return q.Answer.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(x => Normalise(x) == mine);
    }

    private static bool TryNumber(string s, out decimal value) =>
        decimal.TryParse(s.Trim().Replace(",", "").Replace(" ", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out value);

    /// <summary>Checks a puzzle's questions before it is saved.</summary>
    public static void Validate(IReadOnlyList<PuzzleQuestion> questions)
    {
        if (questions.Count is 0 or > Puzzle.MaxQuestions) throw new DomainException($"Add between 1 and {Puzzle.MaxQuestions} questions.", "invalid_questions");
        foreach (var q in questions)
        {
            if (string.IsNullOrWhiteSpace(q.Prompt)) throw new DomainException("Every question needs its text.", "invalid_questions");
            if (string.IsNullOrWhiteSpace(q.Answer)) throw new DomainException("Every question needs its answer.", "invalid_questions");
            if (q.Kind == AnswerKind.Choice && (q.Options.Count is < 2 or > 6 || !q.Options.Any(o => Normalise(o) == Normalise(q.Answer))))
                throw new DomainException("A choice question needs 2 to 6 options, and the answer must be one of them.", "invalid_questions");
            if (q.Kind == AnswerKind.Number && !TryNumber(q.Answer, out _)) throw new DomainException("The answer to a number question must be a number.", "invalid_questions");
        }
    }

    /// <summary>
    /// Days in a row with something solved, counting back from today; a streak still counts when today has nothing yet
    /// but yesterday has (the student can still keep it).
    /// </summary>
    public static int Streak(IEnumerable<DateOnly> days, DateOnly today)
    {
        var set = days.ToHashSet();
        var day = set.Contains(today) ? today : today.AddDays(-1);
        var n = 0;
        while (set.Contains(day)) { n++; day = day.AddDays(-1); }
        return n;
    }

    /// <summary>The longest run of days in a row.</summary>
    public static int BestStreak(IEnumerable<DateOnly> days)
    {
        int best = 0, run = 0;
        DateOnly? last = null;
        foreach (var d in days.Distinct().Order())
        {
            run = last is { } l && d == l.AddDays(1) ? run + 1 : 1;
            best = Math.Max(best, run);
            last = d;
        }
        return best;
    }

    public static IReadOnlyList<PlayBadge> Badges(PlayStats s) =>
    [
        new("first", "First star", "Earn your first star", s.Stars >= 1),
        new("stars25", "Star collector", "Earn 25 stars", s.Stars >= 25),
        new("stars100", "Star champion", "Earn 100 stars", s.Stars >= 100),
        new("streak3", "On a roll", "Solve something 3 days in a row", s.BestStreak >= 3),
        new("streak7", "Full week", "Solve something 7 days in a row", s.BestStreak >= 7),
        new("thinker", "Thinker", "Solve 10 brain teasers or maths questions", s.PuzzlesSolved >= 10),
        new("watcher", "Sharp eyes", "Finish 3 video quizzes", s.VideoQuizzes >= 3),
        new("sudoku", "Number wizard", "Solve 5 Sudoku puzzles", s.Sudokus >= 5),
        new("words", "Word hunter", "Win 5 word games", s.WordGames >= 5),
        new("chess", "Checkmate", "Win a game of chess", s.ChessWins >= 1),
        new("hard", "Fearless", "Win any game on Hard", s.HardWins >= 1),
    ];

    /// <summary>A person's first name only, for the leaderboard: other students never see a full name.</summary>
    public static string FirstName(string fullName)
    {
        var first = fullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Student";
        return first.Length > 20 ? first[..20] : first;
    }
}

/// <summary>
/// A small random generator whose sequence is the same on every machine and run, so the day's puzzle can be rebuilt
/// from its seed whenever it is needed (System.Random makes no such promise across versions).
/// </summary>
public sealed class StableRandom
{
    private uint _s;
    public StableRandom(uint seed) => _s = seed == 0 ? 0x9E3779B9 : seed;
    public StableRandom(string seed) : this(Hash(seed)) { }

    public uint NextUInt()
    {
        _s ^= _s << 13;
        _s ^= _s >> 17;
        _s ^= _s << 5;
        return _s;
    }

    public int Next(int max) => (int)(NextUInt() % (uint)max);

    public void Shuffle<T>(IList<T> items)
    {
        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    /// <summary>FNV-1a: the same text always gives the same number (string.GetHashCode differs per process).</summary>
    public static uint Hash(string text)
    {
        var h = 2166136261;
        foreach (var c in text) { h ^= c; h *= 16777619; }
        return h;
    }
}
