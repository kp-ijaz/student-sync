using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Contracts;
using StudentSync.Domain.Common;
using StudentSync.Domain.Play;

namespace StudentSync.Application.Play;

/// <summary>
/// The four games (owner request 2026-12-22). Every student gets the same puzzle of a game and level on a day, built
/// from a seed, and the server decides the result: a Sudoku grid and found words are checked against the puzzle, the
/// hidden word never leaves the server before the round ends, and chess is played against the server's own engine.
/// Each round's stars are earned once (one row per student, game, level and day). Every action passes the play gate.
/// </summary>
public sealed class GameService(IAppDbContext db, PlayService play, IClock clock, CentreService centre)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // A student's Sudoku of the day is built once and kept while they play (emptied when it grows past 2,000 entries).
    private static readonly ConcurrentDictionary<string, SudokuPuzzle> Sudokus = new();
    /// <summary>Half-moves after which a chess game is called a draw, so a round cannot go on for ever.</summary>
    public const int MaxChessPlies = 400;

    private static int Level(int level) => level is >= 1 and <= 3 ? level : throw RequestValidationException.For("level", "Choose Easy, Medium or Hard.");
    private static string Seed(GameKind game, int level, DateOnly day) => $"{game}:{level}:{day:yyyyMMdd}";
    /// <summary>Each student gets their own puzzle of the day (grid, hidden words, hidden word): the first to solve one cannot pass the answer on.</summary>
    private static string Seed(GameKind game, int level, DateOnly day, Guid student) => $"{Seed(game, level, day)}:{student:N}";

    private async Task<(Guid Me, DateOnly Day)> EnterAsync(CancellationToken ct)
    {
        var me = await play.StudentAsync(ct);
        await play.EnterGameAsync(me, ct);
        return (me, await centre.TodayAsync(ct));
    }

    private async Task<GameRound> RoundAsync(Guid me, GameKind game, int level, DateOnly day, CancellationToken ct)
    {
        var round = await db.GameRounds.FirstOrDefaultAsync(r => r.StudentId == me && r.Game == game && r.Level == level && r.Day == day, ct);
        if (round is not null) return round;
        db.GameRounds.Add(round = new GameRound { StudentId = me, Game = game, Level = level, Day = day });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // The same round was opened twice at the same moment: use the one that was saved first.
            db.GameRounds.Remove(round);
            round = await db.GameRounds.FirstAsync(r => r.StudentId == me && r.Game == game && r.Level == level && r.Day == day, ct);
        }
        return round;
    }

    private void Finish(GameRound round, bool won, bool draw = false)
    {
        (round.Finished, round.Won, round.FinishedAtUtc) = (true, won, clock.UtcNow);
        // Stars of a round are earned once: playing the day's game again never adds more.
        round.StarsEarned = Math.Max(round.StarsEarned, PlayRules.GameStars(round.Game, round.Level, won, draw));
    }

    // ---------------- Sudoku ----------------

    private static SudokuPuzzle SudokuFor(string seed, int level)
    {
        if (Sudokus.Count > 2000) Sudokus.Clear();
        return Sudokus.GetOrAdd(seed, s => Sudoku.Generate(s, level));
    }

    public async Task<SudokuDto> SudokuAsync(int level, CancellationToken ct)
    {
        var (me, day) = await EnterAsync(ct);
        var round = await RoundAsync(me, GameKind.Sudoku, Level(level), day, ct);
        var puzzle = SudokuFor(Seed(GameKind.Sudoku, level, day, me), level);
        return new SudokuDto(level, puzzle.GivensText, round.Finished, round.StarsEarned, round.Finished ? string.Concat(puzzle.Solution) : null);
    }

    public async Task<GameResultDto> SubmitSudokuAsync(SudokuSubmit r, CancellationToken ct)
    {
        var (me, day) = await EnterAsync(ct);
        var round = await RoundAsync(me, GameKind.Sudoku, Level(r.Level), day, ct);
        if (round.Finished) return new GameResultDto(true, round.StarsEarned, "You already solved today's puzzle.");
        if (!Sudoku.IsSolved(SudokuFor(Seed(GameKind.Sudoku, r.Level, day, me), r.Level), r.Grid))
            return new GameResultDto(false, 0, "Not solved yet: a number is missing or in the wrong place.");
        Finish(round, true);
        await db.SaveChangesAsync(ct);
        return new GameResultDto(true, round.StarsEarned, "Solved!");
    }

    // ---------------- Word search ----------------

    public async Task<WordSearchDto> WordSearchAsync(int level, CancellationToken ct)
    {
        var (me, day) = await EnterAsync(ct);
        var round = await RoundAsync(me, GameKind.WordSearch, Level(level), day, ct);
        var p = WordSearch.Generate(Seed(GameKind.WordSearch, level, day, me), level);
        return new WordSearchDto(level, p.Theme, p.Rows, p.Words, round.Finished, round.StarsEarned);
    }

    /// <summary>Says which word, if any, lies between two cells the student chose.</summary>
    public async Task<WordSearchFound> CheckWordAsync(WordSearchCheck r, CancellationToken ct)
    {
        var (me, day) = await EnterAsync(ct);
        var p = WordSearch.Generate(Seed(GameKind.WordSearch, Level(r.Level), day, me), r.Level);
        return new WordSearchFound(r.Line is { } l ? WordSearch.WordBetween(p, l.R1, l.C1, l.R2, l.C2) : null);
    }

    public async Task<GameResultDto> SubmitWordSearchAsync(WordSearchSubmit r, CancellationToken ct)
    {
        var (me, day) = await EnterAsync(ct);
        var round = await RoundAsync(me, GameKind.WordSearch, Level(r.Level), day, ct);
        if (round.Finished) return new GameResultDto(true, round.StarsEarned, "You already finished today's puzzle.");
        var p = WordSearch.Generate(Seed(GameKind.WordSearch, r.Level, day, me), r.Level);
        if (r.Found is null || r.Found.Count > 50 || !WordSearch.AllFound(p, r.Found.Select(f => (f.R1, f.C1, f.R2, f.C2))))
            return new GameResultDto(false, 0, "Some words are still hidden.");
        Finish(round, true);
        await db.SaveChangesAsync(ct);
        return new GameResultDto(true, round.StarsEarned, "All words found!");
    }

    // ---------------- Guess the word ----------------

    private static List<string> Strings(GameRound round) => JsonSerializer.Deserialize<List<string>>(round.StateJson, Json) ?? [];

    private static WordGuessDto GuessView(GameRound round, string answer)
    {
        var guesses = Strings(round);
        return new WordGuessDto(round.Level, answer.Length, PlayRules.MaxGuesses, guesses.Select(g => new GuessRowDto(g, WordGuess.Mark(answer, g))).ToList(),
            round.Finished, round.Won, round.Finished ? answer : null, round.StarsEarned);
    }

    public async Task<WordGuessDto> WordGuessAsync(int level, CancellationToken ct)
    {
        var (me, day) = await EnterAsync(ct);
        var round = await RoundAsync(me, GameKind.WordGuess, Level(level), day, ct);
        return GuessView(round, WordGuess.Pick(Seed(GameKind.WordGuess, level, day, me), level));
    }

    public async Task<WordGuessDto> GuessAsync(GuessRequest r, CancellationToken ct)
    {
        var (me, day) = await EnterAsync(ct);
        var round = await RoundAsync(me, GameKind.WordGuess, Level(r.Level), day, ct);
        var answer = WordGuess.Pick(Seed(GameKind.WordGuess, r.Level, day, me), r.Level);
        if (round.Finished) return GuessView(round, answer);
        var guess = WordGuess.Clean(r.Word, answer.Length) ?? throw RequestValidationException.For("word", $"Type a word of {answer.Length} letters.");
        var guesses = Strings(round);
        guesses.Add(guess);
        round.StateJson = JsonSerializer.Serialize(guesses, Json);
        if (guess == answer) Finish(round, true);
        else if (guesses.Count >= PlayRules.MaxGuesses) Finish(round, false);
        await db.SaveChangesAsync(ct);
        return GuessView(round, answer);
    }

    // ---------------- Chess (the student plays white against the server) ----------------

    private static ChessGame Replay(GameRound round)
    {
        var game = ChessGame.Start();
        foreach (var move in Strings(round))
            if (!game.TryMove(move)) break; // never happens for moves this service saved
        return game;
    }

    private static ChessDto ChessView(GameRound round, ChessGame game)
    {
        var board = new char[64];
        for (var rank = 7; rank >= 0; rank--)
            for (var file = 0; file < 8; file++)
                board[(7 - rank) * 8 + file] = game.PieceAt(file, rank);
        var tooLong = game.Outcome == ChessOutcome.Playing && game.Moves.Count >= MaxChessPlies;
        return new ChessDto(round.Level, new string(board), game.WhiteToMove && !round.Finished, round.Finished ? [] : game.LegalMoves(), game.LastMove, game.InCheck,
            tooLong ? ChessOutcome.Draw : game.Outcome, tooLong ? "Too many moves" : game.OutcomeReason, game.Moves.Count, round.StarsEarned,
            PlayRules.GameStars(GameKind.Chess, round.Level, true));
    }

    public async Task<ChessDto> ChessAsync(int level, CancellationToken ct)
    {
        var (me, day) = await EnterAsync(ct);
        var round = await RoundAsync(me, GameKind.Chess, Level(level), day, ct);
        return ChessView(round, Replay(round));
    }

    /// <summary>Plays the student's move, then the engine's reply. The engine's choice depends only on the position and the round.</summary>
    public async Task<ChessDto> ChessMoveAsync(ChessMoveRequest r, CancellationToken ct)
    {
        var (me, day) = await EnterAsync(ct);
        var round = await RoundAsync(me, GameKind.Chess, Level(r.Level), day, ct);
        if (round.Finished) throw new DomainException("This game is over. Start a new one.", "game_over");
        var game = Replay(round);
        if (!game.WhiteToMove || !game.TryMove((r.Move ?? "").Trim().ToLowerInvariant())) throw RequestValidationException.For("move", "That move is not allowed.");
        if (game.Outcome == ChessOutcome.Playing && game.Moves.Count < MaxChessPlies)
        {
            var seed = unchecked((int)StableRandom.Hash($"{round.Id:N}:{game.Moves.Count}"));
            if (ChessEngine.BestMove(game, round.Level, seed) is { } reply) game.TryMove(reply);
        }
        round.StateJson = JsonSerializer.Serialize(game.Moves, Json);
        if (game.Outcome != ChessOutcome.Playing || game.Moves.Count >= MaxChessPlies)
            Finish(round, game.Outcome == ChessOutcome.WhiteWins, draw: game.Outcome != ChessOutcome.WhiteWins && game.Outcome != ChessOutcome.BlackWins);
        await db.SaveChangesAsync(ct);
        return ChessView(round, game);
    }

    /// <summary>Starts today's game again from the first move. Stars already earned today stay; they are not earned twice.</summary>
    public async Task<ChessDto> NewChessAsync(int level, CancellationToken ct)
    {
        var (me, day) = await EnterAsync(ct);
        var round = await RoundAsync(me, GameKind.Chess, Level(level), day, ct);
        (round.StateJson, round.Finished, round.Won, round.FinishedAtUtc) = ("[]", false, false, null);
        await db.SaveChangesAsync(ct);
        return ChessView(round, Replay(round));
    }
}
