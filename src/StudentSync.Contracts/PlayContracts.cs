using StudentSync.Domain.Play;

namespace StudentSync.Contracts;

// Play & learn (owner request 2026-12-22): games and brain questions for students, stars, badges, leaderboard, prizes.

/// <summary>Whether the student may play games right now, and why not. Brain questions are never locked by it.</summary>
public sealed record PlayGateDto(bool Enabled, bool StudyFirst, bool StudiedToday, int DailyMinutes, int UsedSeconds, bool CanPlay, string? Reason);
public sealed record PlayBadgeDto(string Key, string Name, string How, bool Earned);
/// <summary>Today's round of a game at a level, when the student has started it.</summary>
public sealed record GameTileDto(GameKind Game, int Level, bool Finished, bool Won, int StarsEarned);
/// <summary>A leaderboard line: first name and stars only, never a full name or anything else about another student.</summary>
public sealed record LeaderRowDto(int Rank, string FirstName, int Stars, bool Me);
public sealed record PlayHubDto(int Stars, int StarsToSpend, int Streak, int BestStreak, int StarsToday, PlayGateDto Gate, IReadOnlyList<PlayBadgeDto> Badges,
    IReadOnlyList<GameTileDto> Today, bool LeaderboardOn, IReadOnlyList<LeaderRowDto> Leaders, int TeasersLeft, int MathsLeft, int VideosLeft, int Prizes);

public sealed record PuzzleCardDto(Guid Id, PuzzleKind Kind, string Title, PuzzleLevel Level, int Stars, bool Solved, bool Revealed, int StarsEarned, bool HasVideo);
/// <param name="Answer">Sent only once the puzzle is solved or the answer was shown.</param>
public sealed record PuzzleQuestionDto(string Prompt, AnswerKind Kind, IReadOnlyList<string> Options, string? Answer, string? Explanation);
/// <param name="Hint">Sent only after the student asked for it.</param>
public sealed record PuzzleViewDto(Guid Id, PuzzleKind Kind, string Title, string Body, string? VideoUrl, PuzzleLevel Level, int Stars, bool HasHint, string? Hint, int Tries,
    bool Solved, bool Revealed, int StarsEarned, bool CanReveal, IReadOnlyList<PuzzleQuestionDto> Questions);
public sealed record SubmitPuzzleRequest(IReadOnlyList<string?> Answers);
public sealed record SubmitPuzzleResponse(bool Solved, IReadOnlyList<bool> Correct, int StarsEarned, PuzzleViewDto Puzzle);

public sealed record GameResultDto(bool Won, int StarsEarned, string Message);
/// <param name="Solution">Sent only once the student has solved it, so the finished grid can be shown.</param>
public sealed record SudokuDto(int Level, string Givens, bool Finished, int StarsEarned, string? Solution = null);
public sealed record SudokuSubmit(int Level, string Grid);
public sealed record WordLine(int R1, int C1, int R2, int C2);
public sealed record WordSearchDto(int Level, string Theme, IReadOnlyList<string> Rows, IReadOnlyList<string> Words, bool Finished, int StarsEarned);
public sealed record WordSearchCheck(int Level, WordLine Line);
public sealed record WordSearchFound(string? Word);
public sealed record WordSearchSubmit(int Level, IReadOnlyList<WordLine> Found);
public sealed record GuessRowDto(string Word, IReadOnlyList<LetterMark> Marks);
/// <param name="Answer">Sent only when the round is over.</param>
public sealed record WordGuessDto(int Level, int Letters, int MaxGuesses, IReadOnlyList<GuessRowDto> Guesses, bool Finished, bool Won, string? Answer, int StarsEarned);
public sealed record GuessRequest(int Level, string Word);
/// <param name="Board">64 characters, rank 8 first, file a first: upper case white, lower case black, '.' empty.</param>
public sealed record ChessDto(int Level, string Board, bool YourMove, IReadOnlyList<string> LegalMoves, string? LastMove, bool InCheck, ChessOutcome Outcome, string? OutcomeReason,
    int MovesPlayed, int StarsEarned, int StarsForWin);
public sealed record ChessMoveRequest(int Level, string Move);

public sealed record StudentPrizeDto(Guid Id, string Name, string? Description, int Stars, bool CanAfford);
public sealed record PrizeClaimDto(Guid Id, Guid StudentId, string StudentName, string PrizeName, int Stars, PrizeClaimStatus Status, DateTime RequestedAtUtc, string? Note);
public sealed record StudentPrizesDto(int StarsToSpend, IReadOnlyList<StudentPrizeDto> Prizes, IReadOnlyList<PrizeClaimDto> Mine);

// ---- Teachers and the admin ----
public sealed record PuzzleEditDto(Guid Id, PuzzleKind Kind, string Title, string Body, string? VideoUrl, PuzzleLevel Level, int Stars, string? Hint, bool IsPublished, bool BuiltIn,
    bool CanEdit, string? Author, int SolvedBy, IReadOnlyList<PuzzleQuestion> Questions);
public sealed record SavePuzzleRequest(PuzzleKind Kind, string Title, string Body, string? VideoUrl, PuzzleLevel Level, int Stars, string? Hint, bool IsPublished,
    IReadOnlyList<PuzzleQuestion> Questions);
public sealed record PlaySettingsDto(bool Enabled, int DailyMinutes, bool StudyFirst, bool Leaderboard);
public sealed record PrizeDto(Guid Id, string Name, string? Description, int Stars, bool IsActive, int Claims);
public sealed record SavePrizeRequest(string Name, string? Description, int Stars, bool IsActive = true);
public sealed record DecideClaimRequest(bool Give, string? Note = null);
public sealed record StudentStarsDto(Guid StudentId, string Name, string? ClassName, int Stars, int Spent, int Streak, int PuzzlesSolved, int GamesWon, DateOnly? LastPlayed);

public static class PlayLabels
{
    public static string Kind(PuzzleKind k) => k switch { PuzzleKind.Teaser => "Brain teaser", PuzzleKind.Maths => "Maths question", _ => "Video quiz" };
    public static string Level(PuzzleLevel l) => l switch { PuzzleLevel.Junior => "Classes 1–5", PuzzleLevel.Middle => "Classes 6–8", PuzzleLevel.Senior => "Classes 9–12", _ => "Every class" };
    public static string Game(GameKind g) => g switch { GameKind.Sudoku => "Sudoku", GameKind.WordSearch => "Word search", GameKind.WordGuess => "Guess the word", _ => "Chess" };
    public static string Level(int level) => level switch { 1 => "Easy", 2 => "Medium", _ => "Hard" };
    public static string Answer(AnswerKind k) => k switch { AnswerKind.Choice => "Choose one", AnswerKind.Number => "A number", _ => "A word or phrase" };
    public static string Status(PrizeClaimStatus s) => s switch { PrizeClaimStatus.Requested => "Asked for", PrizeClaimStatus.Given => "Given", _ => "Refused" };
}
